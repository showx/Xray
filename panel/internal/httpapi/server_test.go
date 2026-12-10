package httpapi

import (
	"encoding/base64"
	"encoding/json"
	"mime"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"testing/fstest"

	"xraypanel/internal/store"
)

func TestAdminAndPerAccountSubscription(t *testing.T) {
	db, err := store.Open(t.TempDir())
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	handler := Handler(db, fstest.MapFS{"index.html": {Data: []byte("test UI")}}, "fixture-token", "https://panel.example", "")
	var cookie *http.Cookie
	req := func(method, path, body string, want int) *httptest.ResponseRecorder {
		t.Helper()
		r := httptest.NewRequest(method, "https://panel.example"+path, strings.NewReader(body))
		r.Header.Set("Content-Type", "application/json")
		r.Header.Set("Origin", "https://panel.example")
		if cookie != nil {
			r.AddCookie(cookie)
		}
		out := httptest.NewRecorder()
		handler.ServeHTTP(out, r)
		if out.Code != want {
			t.Fatalf("%s %s: got %d want %d: %s", method, path, out.Code, want, out.Body.String())
		}
		return out
	}
	req("GET", "/api/users", "", 401)
	req("POST", "/api/users/batch", `{"names":["private"]}`, 401)
	req("PATCH", "/api/users/1/enabled", `{"enabled":false}`, 401)
	session := req("GET", "/api/session", "", 200)
	var info struct {
		PublicURL         string `json:"public_url"`
		Title             string `json:"title"`
		SubscriptionTitle string `json:"subscription_title"`
	}
	if err := json.Unmarshal(session.Body.Bytes(), &info); err != nil || info.PublicURL != "https://panel.example" || info.SubscriptionTitle != "Xray 订阅" {
		t.Fatal("missing default subscription settings")
	}
	req("POST", "/api/setup", `{"username":"owner","password":"temporary-password","setup_token":"wrong"}`, 403)
	out := req("POST", "/api/setup", `{"username":"owner","password":"temporary-password","setup_token":"fixture-token"}`, 200)
	cookie = out.Result().Cookies()[0]
	if !cookie.HttpOnly || !cookie.Secure || cookie.SameSite != http.SameSiteStrictMode {
		t.Fatalf("invalid session attributes")
	}
	req("POST", "/api/users", `{"name":"alice","enabled":true}`, 200)
	users := req("GET", "/api/users", "", 200)
	var list []struct {
		Token string `json:"token"`
	}
	if err = json.Unmarshal(users.Body.Bytes(), &list); err != nil || len(list) != 1 || list[0].Token == "" || strings.Contains(users.Body.String(), "hy_password") {
		t.Fatal("user list schema")
	}
	token := list[0].Token
	req("PATCH", "/api/users/1/enabled", `{}`, 400)
	req("PATCH", "/api/users/1/enabled", `{"enabled":null}`, 400)
	req("PATCH", "/api/users/2/enabled", `{"enabled":false}`, 404)
	req("PATCH", "/api/users/1/enabled", `{"enabled":false}`, 204)
	req("GET", "/sub/"+token, "", 404)
	req("PATCH", "/api/users/1/enabled", `{"enabled":true}`, 204)
	if res := req("GET", "/sub/"+token+"?format=v2rayn", "", 200); res.Header().Get("Content-Disposition") != "" || res.Header().Get("Profile-Title") != "" {
		t.Fatal("unexpected Clash metadata on v2rayn subscription")
	}
	checkClashTitle := func(format, want string) {
		t.Helper()
		res := req("GET", "/sub/"+token+"?format="+format, "", 200)
		_, params, err := mime.ParseMediaType(res.Header().Get("Content-Disposition"))
		if err != nil || params["filename"] != want {
			t.Fatalf("invalid subscription filename: %s", res.Header().Get("Content-Disposition"))
		}
		if got := res.Header().Get("Profile-Title"); got != "base64:"+base64.StdEncoding.EncodeToString([]byte(want)) {
			t.Fatalf("invalid profile title: %s", got)
		}
	}
	checkClashTitle("clash", "Xray 订阅")
	const customTitle = "香港 A&B + 50% #1"
	req("PUT", "/api/settings", `{"title":"内网面板","subscription_title":" 香港 A&B + 50% #1 "}`, 204)
	req("PUT", "/api/settings", `{"title":"管理面板"}`, 204)
	req("PUT", "/api/settings", `{"title":"invalid update","subscription_title":"bad\r\nname"}`, 400)
	session = req("GET", "/api/session", "", 200)
	if err := json.Unmarshal(session.Body.Bytes(), &info); err != nil || info.Title != "管理面板" || info.SubscriptionTitle != customTitle {
		t.Fatal("settings update failed to preserve titles")
	}
	checkClashTitle("clashmeta", customTitle)
	req("PUT", "/api/settings", `{"subscription_title":"Home Network"}`, 204)
	checkClashTitle("meta", "Home Network")
	payload := `{"name":"test node","host":"node.example.invalid","auth_type":"password","ssh_secret":"fixture-ssh","ssh_fingerprint":"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"}`
	req("POST", "/api/nodes", payload, 200)
	req("POST", "/api/nodes/1/provision", "{}", 202)
	if body := req("GET", "/api/nodes/1/links?user_id=1", "", 200).Body.String(); strings.TrimSpace(body) != "[]" {
		t.Fatal("draft node was published")
	}
	job, target, _, err := db.Claim()
	if err != nil {
		t.Fatal(err)
	}
	target.PublicKey = "fixture-public"
	target.ShortID = "11223344"
	if err = db.Finish(job, target, nil); err != nil {
		t.Fatal(err)
	}
	if body := req("GET", "/api/nodes/1/links?user_id=1", "", 200).Body.String(); !strings.Contains(body, "vless://") {
		t.Fatal("published share link missing")
	}
	if body := req("GET", "/api/nodes", "", 200).Body.String(); strings.Contains(body, "fixture-ssh") {
		t.Fatal("node credentials exposed in list")
	}
	if body := req("GET", "/api/jobs", "", 200).Body.String(); !strings.Contains(body, `"node_id":1`) {
		t.Fatal("job list schema")
	}
	req("POST", "/api/users/1/rotate", "{}", 204)
	req("GET", "/sub/"+token, "", 404)
	req("PUT", "/api/users/1", `{"name":"alice","enabled":false}`, 200)
	beforeJobs, err := db.Jobs()
	if err != nil {
		t.Fatal(err)
	}
	req("POST", "/api/users/batch", `{"names":[]}`, 400)
	req("POST", "/api/users/batch", `{"names":["临时"," "]}`, 400)
	req("POST", "/api/users/batch", `{"names":["临时","alice"]}`, 409)
	req("POST", "/api/users/batch", `{"names":["临时"," 临时 "]}`, 409)
	req("POST", "/api/users/batch", `{"names":[`+strings.Repeat(`"x",`, 100)+`"x"]}`, 400)
	created := req("POST", "/api/users/batch", `{"names":[" 临时 ","第二个"],"enabled":false,"remark":" 测试 "}`, 200)
	var result struct{ IDs []int64 }
	if err := json.Unmarshal(created.Body.Bytes(), &result); err != nil || len(result.IDs) != 2 {
		t.Fatal("batch response must include both account IDs")
	}
	accounts, err := db.Users()
	if err != nil || len(accounts) != 3 {
		t.Fatal("failed batch left partial accounts", err)
	}
	for i, name := range []string{"临时", "第二个"} {
		u := accounts[i+1]
		if u.ID != result.IDs[i] || u.Name != name || u.Enabled || u.Remark != "测试" {
			t.Fatalf("unexpected account at batch position %d", i)
		}
		if u.Token == "" || u.UUID == "" || u.HYPassword == "" {
			t.Fatal("missing batch account credential")
		}
	}
	a, b := accounts[1], accounts[2]
	if a.UUID == b.UUID || a.Token == b.Token || a.HYPassword == b.HYPassword {
		t.Fatal("batch accounts shared credentials")
	}
	afterJobs, err := db.Jobs()
	if err != nil || len(afterJobs) != len(beforeJobs)+1 {
		t.Fatal("batch must enqueue one sync for the node", err)
	}
	req("POST", "/api/logout", "{}", 204)
	req("GET", "/api/users", "", 401)
	req("POST", "/api/login", `{"username":"owner","password":"temporary-password"}`, 200)
}

func TestPublicSubscriptionsWithLocalAdmin(t *testing.T) {
	const admin = "http://127.0.0.1:18080"
	const subscriptions = "https://192.0.2.5:8443"
	db, err := store.Open(t.TempDir())
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	handler := Handler(db, fstest.MapFS{}, "local-test", "", subscriptions)
	session := httptest.NewRecorder()
	handler.ServeHTTP(session, httptest.NewRequest(http.MethodGet, admin+"/api/session", nil))
	var info struct {
		PublicURL string `json:"public_url"`
	}
	if err := json.Unmarshal(session.Body.Bytes(), &info); err != nil || info.PublicURL != subscriptions {
		t.Fatal("wrong subscription origin")
	}

	for _, tc := range []struct {
		origin string
		want   int
	}{{subscriptions, http.StatusForbidden}, {admin, http.StatusOK}} {
		r := httptest.NewRequest(http.MethodPost, admin+"/api/setup", strings.NewReader(`{"username":"owner","password":"temporary-password","setup_token":"local-test"}`))
		r.Header.Set("Origin", tc.origin)
		r.Header.Set("Content-Type", "application/json")
		out := httptest.NewRecorder()
		handler.ServeHTTP(out, r)
		if out.Code != tc.want {
			t.Fatalf("origin %s: got %d, want %d", tc.origin, out.Code, tc.want)
		}
		if out.Code == http.StatusOK {
			cookies := out.Result().Cookies()
			if len(cookies) != 1 || cookies[0].Secure || !cookies[0].HttpOnly || cookies[0].SameSite != http.SameSiteStrictMode {
				t.Fatal("wrong session cookie for the local admin")
			}
		}
	}
}
