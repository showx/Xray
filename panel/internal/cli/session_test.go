package cli

import (
	"bytes"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"os"
	"runtime"
	"strings"
	"testing"
	"testing/fstest"

	"xraypanel/internal/httpapi"
	"xraypanel/internal/store"
)

func TestLocalAdminSession(t *testing.T) {
	dir := t.TempDir()
	t.Setenv("XDG_CONFIG_HOME", dir)
	t.Setenv("AppData", dir)
	if runtime.GOOS == "darwin" {
		t.Setenv("HOME", dir)
	}
	db, err := store.Open(t.TempDir())
	if err != nil {
		t.Fatal(err)
	}
	defer db.Close()
	const password = " test-password with spaces "
	if err := db.CreateAdmin("admin", password); err != nil {
		t.Fatal(err)
	}
	// The web handler sets Secure cookies when a public HTTPS origin is configured.
	s := httptest.NewServer(httpapi.Handler(db, fstest.MapFS{}, "", "https://panel.example", ""))
	defer s.Close()
	host, port, _ := net.SplitHostPort(s.Listener.Addr().String())
	t.Setenv("PANEL_HOST", host)
	t.Setenv("PANEL_PORT", port)
	var out bytes.Buffer
	run := func(input string, args ...string) error {
		out.Reset()
		return Run(args, strings.NewReader(input), &out, io.Discard)
	}
	if err := run("", "status"); err != nil {
		t.Fatal(err)
	}
	if err := run("", "users"); err == nil {
		t.Fatal("expected login requirement")
	}
	if err := run("wrong\n", "login", "admin"); err == nil {
		t.Fatal("bad password accepted")
	}
	if err := run(password+"\r\n", "login", "admin"); err != nil {
		t.Fatal(err)
	}
	c, _ := newClient(host, port)
	path, _ := c.sessionPath()
	b, err := os.ReadFile(path)
	if err != nil || len(b) == 0 || bytes.Contains(b, []byte(password)) || bytes.Contains(out.Bytes(), b) {
		t.Fatal("invalid saved session or exposed credentials")
	}
	if runtime.GOOS != "windows" {
		fi, err := os.Stat(path)
		if err != nil || fi.Mode().Perm()&0077 != 0 {
			t.Fatal("session is readable by other accounts")
		}
	}
	if err := run("", "user", "add", "应急测试"); err != nil {
		t.Fatal(err)
	}
	if err := run("", "user", "disable", "1"); err != nil {
		t.Fatal(err)
	}
	u, err := db.User(1)
	if err != nil || u.Enabled || u.Name != "应急测试" {
		t.Fatal("user change missing from panel database")
	}
	if err := run("", "logout"); err != nil {
		t.Fatal(err)
	}
	if _, err := db.Session(string(b)); err == nil {
		t.Fatal("session still valid after logout")
	}
	if _, err := os.Stat(path); !os.IsNotExist(err) {
		t.Fatal("local session still present after logout")
	}
}

func TestCredentialsStayOnLocalListener(t *testing.T) {
	for _, host := range []string{"panel.example", "192.0.2.1", "127.0.0.1/path"} {
		if _, err := newClient(host, "8080"); err == nil {
			t.Errorf("accepted host %q", host)
		}
	}
	dst := httptest.NewServer(http.HandlerFunc(func(http.ResponseWriter, *http.Request) {
		t.Error("client followed redirect with credentials")
	}))
	defer dst.Close()
	src := httptest.NewServer(http.RedirectHandler(dst.URL, http.StatusTemporaryRedirect))
	defer src.Close()
	host, port, _ := net.SplitHostPort(src.Listener.Addr().String())
	c, err := newClient(host, port)
	if err != nil {
		t.Fatal(err)
	}
	defer c.http.CloseIdleConnections()
	if err := c.request(http.MethodPost, "/api/login", map[string]string{"password": "test"}, nil); err == nil {
		t.Fatal("expected redirect to be refused")
	}
}
