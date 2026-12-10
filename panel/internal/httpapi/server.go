// Package httpapi serves the admin API and the per-account subscription endpoint.
package httpapi

import (
	"crypto/subtle"
	"database/sql"
	"encoding/json"
	"errors"
	"io"
	"io/fs"
	"log"
	"mime"
	"net"
	"net/http"
	"net/url"
	"strconv"
	"strings"
	"sync"
	"time"
	"unicode"

	"xraypanel/internal/store"
)

type server struct {
	db                       *store.Store
	setupToken, publicOrigin string
	subscriptionOrigin       string
	mu                       sync.Mutex
	failures                 map[string]attempt
}

type attempt struct {
	count int
	until time.Time
}

func Handler(db *store.Store, ui fs.FS, setupToken, publicOrigin, subscriptionOrigin string) http.Handler {
	if subscriptionOrigin == "" {
		subscriptionOrigin = publicOrigin
	}
	s := &server{
		db: db, setupToken: setupToken, publicOrigin: publicOrigin,
		subscriptionOrigin: subscriptionOrigin, failures: make(map[string]attempt),
	}
	m := http.NewServeMux()
	m.HandleFunc("GET /healthz", func(w http.ResponseWriter, _ *http.Request) { jsonOut(w, 200, map[string]bool{"ok": true}) })
	m.HandleFunc("GET /api/session", s.session)
	m.HandleFunc("POST /api/login", s.login)
	m.HandleFunc("POST /api/setup", s.setup)
	m.HandleFunc("POST /api/logout", s.protect(s.logout))
	m.HandleFunc("PUT /api/settings", s.protect(s.settings))
	m.HandleFunc("GET /api/users", s.protect(s.users))
	m.HandleFunc("POST /api/users", s.protect(s.saveUser))
	m.HandleFunc("POST /api/users/batch", s.protect(s.createUsers))
	m.HandleFunc("PUT /api/users/{id}", s.protect(s.saveUser))
	m.HandleFunc("PATCH /api/users/{id}/enabled", s.protect(s.setUserEnabled))
	m.HandleFunc("DELETE /api/users/{id}", s.protect(s.deleteUser))
	m.HandleFunc("POST /api/users/{id}/rotate", s.protect(s.rotateToken))
	m.HandleFunc("POST /api/users/{id}/rotate-credentials", s.protect(s.rotateCredentials))
	m.HandleFunc("GET /api/nodes", s.protect(s.nodes))
	m.HandleFunc("GET /api/nodes/{id}/links", s.protect(s.links))
	m.HandleFunc("POST /api/nodes", s.protect(s.saveNode))
	m.HandleFunc("PUT /api/nodes/{id}", s.protect(s.saveNode))
	m.HandleFunc("DELETE /api/nodes/{id}", s.protect(s.deleteNode))
	m.HandleFunc("POST /api/nodes/{id}/{action}", s.protect(s.enqueue))
	m.HandleFunc("GET /api/jobs", s.protect(s.jobs))
	m.HandleFunc("GET /sub/{token}", s.subscription)
	m.Handle("GET /api/", http.NotFoundHandler())
	m.Handle("GET /", http.FileServerFS(ui))
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("X-Content-Type-Options", "nosniff")
		w.Header().Set("Referrer-Policy", "no-referrer")
		w.Header().Set("Content-Security-Policy", "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'")
		w.Header().Set("Cache-Control", "no-store")
		if r.Method != http.MethodGet && r.Method != http.MethodHead {
			// Browsers cannot issue these mutations with a simple cross-site HTML form.
			if origin := r.Header.Get("Origin"); origin != "" && !s.acceptOrigin(origin, r) {
				fail(w, 403, "请求来源不匹配")
				return
			}
			if r.Header.Get("Sec-Fetch-Site") == "cross-site" {
				fail(w, 403, "跨站请求被拒绝")
				return
			}
			if r.Method != http.MethodDelete {
				mt, _, _ := mime.ParseMediaType(r.Header.Get("Content-Type"))
				if mt != "application/json" {
					fail(w, 415, "需要 JSON 请求")
					return
				}
			}
			r.Body = http.MaxBytesReader(w, r.Body, 256<<10)
		}
		m.ServeHTTP(w, r)
	})
}

func (s *server) acceptOrigin(origin string, r *http.Request) bool {
	if s.publicOrigin != "" {
		return origin == s.publicOrigin
	}
	u, err := url.Parse(origin)
	return err == nil && (u.Scheme == "http" || u.Scheme == "https") && u.Host == r.Host && u.User == nil && u.Path == ""
}

func jsonOut(w http.ResponseWriter, status int, v any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(v)
}
func fail(w http.ResponseWriter, code int, message string) {
	jsonOut(w, code, map[string]string{"error": message})
}

func readJSON(w http.ResponseWriter, r *http.Request, dst any) bool {
	d := json.NewDecoder(r.Body)
	d.DisallowUnknownFields()
	if err := d.Decode(dst); err != nil {
		fail(w, 400, "请求内容或字段无效")
		return false
	}
	if d.Decode(new(any)) != io.EOF {
		fail(w, 400, "请求只能包含一份 JSON")
		return false
	}
	return true
}

func dbError(w http.ResponseWriter, err error) {
	switch {
	case errors.Is(err, sql.ErrNoRows):
		fail(w, 404, "记录不存在或已失效")
	case errors.Is(err, store.ErrConflict):
		fail(w, 409, err.Error())
	case errors.Is(err, store.ErrInvalid):
		fail(w, 400, err.Error())
	default:
		log.Printf("panel database operation failed: %T", err)
		fail(w, 500, "数据库操作失败，请检查服务状态")
	}
}

func pathID(w http.ResponseWriter, r *http.Request) (int64, bool) {
	id, err := strconv.ParseInt(r.PathValue("id"), 10, 64)
	if err != nil || id <= 0 {
		fail(w, 400, "编号无效")
		return 0, false
	}
	return id, true
}

const cookieName = "panel_session"

func (s *server) current(r *http.Request) string {
	c, err := r.Cookie(cookieName)
	if err != nil {
		return ""
	}
	user, _ := s.db.Session(c.Value)
	return user
}
func (s *server) protect(next http.HandlerFunc) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		if s.current(r) == "" {
			fail(w, 401, "请先登录")
			return
		}
		next(w, r)
	}
}
func (s *server) session(w http.ResponseWriter, r *http.Request) {
	exists, err := s.db.AdminExists()
	if err != nil {
		dbError(w, err)
		return
	}
	title, subscriptionTitle, err := s.db.Titles()
	if err != nil {
		dbError(w, err)
		return
	}
	jsonOut(w, 200, map[string]any{
		"setup_required": !exists, "user": s.current(r), "title": title,
		"public_url": s.subscriptionOrigin, "subscription_title": subscriptionTitle,
	})
}

// Bound both the number of hash attempts and the memory used for throttling.
// The direct peer is authoritative. Proxy-specific throttling belongs at the proxy.
func (s *server) allowAttempt(r *http.Request) bool {
	host, _, err := net.SplitHostPort(r.RemoteAddr)
	if err != nil {
		host = r.RemoteAddr
	}
	now := time.Now()
	s.mu.Lock()
	defer s.mu.Unlock()
	item := s.failures[host]
	if !now.Before(item.until) {
		if len(s.failures) >= 4096 {
			for key, v := range s.failures {
				if !now.Before(v.until) {
					delete(s.failures, key)
				}
			}
			if len(s.failures) >= 4096 {
				return false
			}
		}
		item = attempt{until: now.Add(time.Minute)}
	}
	if item.count >= 15 {
		return false
	}
	item.count++
	s.failures[host] = item
	return true
}

func (s *server) setup(w http.ResponseWriter, r *http.Request) {
	var v struct {
		Username, Password string
		SetupToken         string `json:"setup_token"`
	}
	if !s.allowAttempt(r) {
		fail(w, 429, "操作频繁，请稍后重试")
		return
	}
	if !readJSON(w, r, &v) {
		return
	}
	exists, err := s.db.AdminExists()
	if err != nil {
		dbError(w, err)
		return
	}
	if exists {
		fail(w, 409, "管理员已创建")
		return
	}
	if s.setupToken == "" || subtle.ConstantTimeCompare([]byte(v.SetupToken), []byte(s.setupToken)) != 1 {
		fail(w, 403, "初始化令牌无效")
		return
	}
	v.Username = strings.TrimSpace(v.Username)
	if len(v.Username) < 2 || len(v.Username) > 128 || len(v.Password) < 12 || len(v.Password) > 72 {
		fail(w, 400, "用户名需 2 到 128 字节，密码需 12 到 72 字节")
		return
	}
	if err = s.db.CreateAdmin(v.Username, v.Password); err != nil {
		dbError(w, err)
		return
	}
	s.startSession(w, r, v.Username)
}

func (s *server) login(w http.ResponseWriter, r *http.Request) {
	var v struct{ Username, Password string }
	if !s.allowAttempt(r) {
		fail(w, 429, "登录尝试过多，请稍后重试")
		return
	}
	if !readJSON(w, r, &v) {
		return
	}
	v.Username = strings.TrimSpace(v.Username)
	if !s.db.Authenticate(v.Username, v.Password) {
		fail(w, 401, "用户名或密码错误")
		return
	}
	s.startSession(w, r, v.Username)
}

func (s *server) cookie(r *http.Request, value string, maxAge int) *http.Cookie {
	return &http.Cookie{Name: cookieName, Value: value, Path: "/", HttpOnly: true, Secure: r.TLS != nil || s.publicOrigin != "", SameSite: http.SameSiteStrictMode, MaxAge: maxAge}
}
func (s *server) startSession(w http.ResponseWriter, r *http.Request, user string) {
	token, err := s.db.NewSession(user)
	if err != nil {
		dbError(w, err)
		return
	}
	http.SetCookie(w, s.cookie(r, token, 0))
	jsonOut(w, 200, map[string]string{"user": user})
}
func (s *server) logout(w http.ResponseWriter, r *http.Request) {
	c, err := r.Cookie(cookieName)
	if err == nil {
		if err = s.db.Logout(c.Value); err != nil {
			dbError(w, err)
			return
		}
	}
	http.SetCookie(w, s.cookie(r, "", -1))
	w.WriteHeader(204)
}
func (s *server) settings(w http.ResponseWriter, r *http.Request) {
	var input struct {
		Title             *string `json:"title"`
		SubscriptionTitle *string `json:"subscription_title"`
	}
	if !readJSON(w, r, &input) {
		return
	}
	if input.Title == nil && input.SubscriptionTitle == nil {
		fail(w, 400, "请填写面板标题或 Clash 订阅名称")
		return
	}
	for _, value := range []*string{input.Title, input.SubscriptionTitle} {
		if value == nil {
			continue
		}
		*value = strings.TrimSpace(*value)
		if *value == "" || len([]rune(*value)) > 80 {
			fail(w, 400, "标题需 1 到 80 个字符")
			return
		}
	}
	if input.SubscriptionTitle != nil && strings.ContainsFunc(*input.SubscriptionTitle, unicode.IsControl) {
		fail(w, 400, "Clash 订阅名称不能包含控制字符")
		return
	}
	if err := s.db.SetTitles(input.Title, input.SubscriptionTitle); err != nil {
		dbError(w, err)
		return
	}
	w.WriteHeader(204)
}
