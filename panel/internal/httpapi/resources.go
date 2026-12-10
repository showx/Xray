package httpapi

import (
	"encoding/base64"
	"net/http"
	"net/url"
	"strconv"
	"strings"

	"github.com/google/uuid"
	"xraypanel/internal/domain"
	"xraypanel/internal/node"
	"xraypanel/internal/store"
)

func (s *server) users(w http.ResponseWriter, _ *http.Request) {
	users, err := s.db.Users()
	if err != nil {
		dbError(w, err)
		return
	}
	for i := range users {
		users[i].HYPassword = ""
	}
	if users == nil {
		users = []domain.User{}
	}
	jsonOut(w, 200, users)
}

func (s *server) saveUser(w http.ResponseWriter, r *http.Request) {
	var v struct {
		Name, Remark, UUID string
		Enabled            *bool
	}
	if !readJSON(w, r, &v) {
		return
	}
	u := domain.User{Name: strings.TrimSpace(v.Name), Remark: strings.TrimSpace(v.Remark), Enabled: true}
	if v.Enabled != nil {
		u.Enabled = *v.Enabled
	}
	if u.Name == "" || len([]rune(u.Name)) > 128 || len([]rune(u.Remark)) > 1024 {
		fail(w, 400, "账号名称或备注长度无效")
		return
	}
	if r.Method == http.MethodPut {
		id, ok := pathID(w, r)
		if !ok {
			return
		}
		u.ID = id
	} else if v.UUID != "" {
		id, err := uuid.Parse(v.UUID)
		if err != nil || id == uuid.Nil {
			fail(w, 400, "UUID 无效")
			return
		}
		u.UUID = id.String()
	}
	id, err := s.db.SaveUser(u)
	if err != nil {
		dbError(w, err)
		return
	}
	jsonOut(w, 200, map[string]int64{"id": id})
}

func (s *server) createUsers(w http.ResponseWriter, r *http.Request) {
	var input struct {
		Names   []string `json:"names"`
		Remark  string   `json:"remark"`
		Enabled bool     `json:"enabled"`
	}
	input.Enabled = true
	if !readJSON(w, r, &input) {
		return
	}
	ids, err := s.db.CreateUsers(input.Names, input.Remark, input.Enabled)
	if err != nil {
		dbError(w, err)
		return
	}
	jsonOut(w, 200, map[string][]int64{"ids": ids})
}

func idMutation(w http.ResponseWriter, r *http.Request, action func(int64) error) {
	id, ok := pathID(w, r)
	if !ok {
		return
	}
	if err := action(id); err != nil {
		dbError(w, err)
		return
	}
	w.WriteHeader(204)
}
func (s *server) deleteUser(w http.ResponseWriter, r *http.Request) {
	idMutation(w, r, s.db.DeleteUser)
}
func (s *server) setUserEnabled(w http.ResponseWriter, r *http.Request) {
	var input struct {
		Enabled *bool `json:"enabled"`
	}
	if !readJSON(w, r, &input) {
		return
	}
	if input.Enabled == nil {
		fail(w, 400, "请指定账号启用状态")
		return
	}
	idMutation(w, r, func(id int64) error { return s.db.SetUserEnabled(id, *input.Enabled) })
}
func (s *server) rotateToken(w http.ResponseWriter, r *http.Request) {
	idMutation(w, r, s.db.RotateToken)
}
func (s *server) rotateCredentials(w http.ResponseWriter, r *http.Request) {
	idMutation(w, r, s.db.RotateCredentials)
}

func (s *server) nodes(w http.ResponseWriter, _ *http.Request) {
	nodes, err := s.db.Nodes()
	if err != nil {
		dbError(w, err)
		return
	}
	if nodes == nil {
		nodes = []domain.Node{}
	}
	for i := range nodes {
		n := &nodes[i]
		n.SSHSecret = ""
		n.PrivateKey = ""
		n.TLSCertPEM = ""
		n.TLSKeyPEM = ""
	}
	jsonOut(w, 200, nodes)
}

func (s *server) saveNode(w http.ResponseWriter, r *http.Request) {
	n := domain.Node{
		Enabled: true, SSHUser: "root", SSHPort: 22, AuthType: "key",
		Protocols: []string{"vless_reality"}, SNI: "www.microsoft.com", Dest: "www.microsoft.com:443",
		PublicPort: 443, PortTrojanReality: 8443, PortTrojanTLS: 9443, PortHysteria2: 5678,
		PortVLESSWSTLS: 2083, PortVLESSGRPCTLS: 2053, WSPath: "/ws", GRPCServiceName: "grpc",
		TLSCertMode: "path",
	}
	if !readJSON(w, r, &n) {
		return
	}
	// Server-managed fields come exclusively from storage.
	n.ID = 0
	n.AppliedVersion = 0
	n.TrafficVersion = 0
	n.DesiredVersion = 0
	n.PrivateKey = ""
	n.PublicKey = ""
	n.ShortID = ""
	n.Status = ""
	n.LastError = ""
	n.CertPin = ""
	n.Name = strings.TrimSpace(n.Name)
	n.Host = strings.TrimSpace(n.Host)
	n.SSHFingerprint = strings.TrimSpace(n.SSHFingerprint)
	// Validate with existing secrets, but keep omitted fields empty for SaveNode
	// to merge against the latest revision inside its write transaction.
	candidate := n
	if r.Method == http.MethodPut {
		id, ok := pathID(w, r)
		if !ok {
			return
		}
		old, err := s.db.Node(id)
		if err != nil {
			dbError(w, err)
			return
		}
		n.ID = id
		n.CertPin = old.CertPin
		if n.SSHSecret == "" {
			candidate.SSHSecret = old.SSHSecret
		}
		if n.TLSKeyPEM == "" {
			candidate.TLSKeyPEM = old.TLSKeyPEM
		}
		if n.TLSCertPEM == "" {
			candidate.TLSCertPEM = old.TLSCertPEM
		}
	}
	if n.Name == "" || len([]rune(n.Name)) > 128 {
		fail(w, 400, "请输入有效节点名称")
		return
	}
	if err := node.Validate(candidate); err != nil {
		fail(w, 400, err.Error())
		return
	}
	id, err := s.db.SaveNode(n)
	if err != nil {
		dbError(w, err)
		return
	}
	jsonOut(w, 200, map[string]int64{"id": id})
}
func (s *server) deleteNode(w http.ResponseWriter, r *http.Request) {
	idMutation(w, r, s.db.DeleteNode)
}
func (s *server) enqueue(w http.ResponseWriter, r *http.Request) {
	id, ok := pathID(w, r)
	if !ok {
		return
	}
	action := r.PathValue("action")
	switch action {
	case "provision", "sync", "check", "retire":
	default:
		fail(w, 404, "未知节点操作")
		return
	}
	if err := s.db.Enqueue(id, action); err != nil {
		dbError(w, err)
		return
	}
	jsonOut(w, 202, map[string]string{"status": "queued"})
}
func (s *server) jobs(w http.ResponseWriter, _ *http.Request) {
	jobs, err := s.db.Jobs()
	if err != nil {
		dbError(w, err)
		return
	}
	if jobs == nil {
		jobs = []store.Job{}
	}
	jsonOut(w, 200, jobs)
}
func (s *server) subscription(w http.ResponseWriter, r *http.Request) {
	user, nodes, err := s.db.Subscription(r.PathValue("token"))
	if err != nil {
		dbError(w, err)
		return
	}
	format := strings.ToLower(r.URL.Query().Get("format"))
	switch format {
	case "", "v2rayn":
		format = "v2rayn"
		w.Header().Set("Content-Type", "text/plain; charset=utf-8")
	case "clash", "clashmeta", "meta":
		format = "clash"
		w.Header().Set("Content-Type", "text/yaml; charset=utf-8")
	default:
		fail(w, 400, "未知订阅格式")
		return
	}
	body, err := node.Subscription(format, user, nodes)
	if err != nil {
		fail(w, 500, "订阅生成失败")
		return
	}
	if format == "clash" {
		_, title, err := s.db.Titles()
		if err != nil {
			dbError(w, err)
			return
		}
		encoded := strings.ReplaceAll(url.QueryEscape(title), "+", "%20")
		fallback := strings.ReplaceAll(encoded, "%20", " ")
		w.Header().Set("Content-Disposition", `inline; filename="`+fallback+`"; filename*=UTF-8''`+encoded)
		w.Header().Set("Profile-Title", "base64:"+base64.StdEncoding.EncodeToString([]byte(title)))
	}
	_, _ = w.Write([]byte(body))
}

func (s *server) links(w http.ResponseWriter, r *http.Request) {
	nodeID, ok := pathID(w, r)
	if !ok {
		return
	}
	userID, err := strconv.ParseInt(r.URL.Query().Get("user_id"), 10, 64)
	if err != nil || userID <= 0 {
		fail(w, 400, "请选择一个账号")
		return
	}
	account, err := s.db.User(userID)
	if err != nil {
		dbError(w, err)
		return
	}
	account, targets, err := s.db.Subscription(account.Token)
	if err != nil {
		dbError(w, err)
		return
	}
	for _, target := range targets {
		if target.ID == nodeID {
			links, err := node.ShareLinks(account, target)
			if err != nil {
				fail(w, 500, "分享链接生成失败")
				return
			}
			jsonOut(w, 200, links)
			return
		}
	}
	jsonOut(w, 200, []node.ShareLink{})
}
