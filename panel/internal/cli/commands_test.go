package cli

import (
	"bytes"
	"encoding/json"
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
)

func commandClient(t *testing.T, handler http.HandlerFunc) *client {
	t.Helper()
	s := httptest.NewServer(handler)
	t.Cleanup(s.Close)
	return &client{baseURL: s.URL, http: s.Client(), token: "test-session"}
}

func TestCommandLists(t *testing.T) {
	const secret = "hidden-test-value"
	for _, tc := range []struct{ command, response, want string }{
		{"nodes", `[{"id":1,"name":"remote\nnode","private_key":"hidden-test-value"}]`, `remote\nnode`},
		{"jobs", `[{"id":1,"status":"queued","last_error":"bad\u001b[31m"}]`, `bad\x1b[31m`},
		{"users", `[{"id":2,"name":"用户\tA","token":"hidden-test-value","uuid":"hidden-test-value","hy_password":"hidden-test-value"}]`, `用户\tA`},
	} {
		t.Run(tc.command, func(t *testing.T) {
			c := commandClient(t, func(w http.ResponseWriter, r *http.Request) {
				if r.URL.Path != "/api/"+tc.command || r.Method != "GET" {
					t.Errorf("unexpected request %s %s", r.Method, r.URL.Path)
				}
				io.WriteString(w, tc.response)
			})
			var out bytes.Buffer
			if err := runCommand(c, []string{tc.command}, &out); err != nil {
				t.Fatal(err)
			}
			if s := out.String(); strings.Contains(s, secret) || strings.ContainsRune(s, '\x1b') || !strings.Contains(s, tc.want) {
				t.Errorf("unexpected table %q", s)
			}
		})
	}
}

func TestCommandMutations(t *testing.T) {
	for _, tc := range []struct{ args, method, path, body, response, want string }{
		{"user add Alice", "POST", "/api/users", `{"name":"Alice"}`, `{"id":21}`, "#21"},
		{"user disable 3", "PATCH", "/api/users/3/enabled", `{"enabled":false}`, "", "已停用"},
		{"user enable 3", "PATCH", "/api/users/3/enabled", `{"enabled":true}`, "", "已启用"},
		{"node provision 4", "POST", "/api/nodes/4/provision", "", "", "已入队"},
		{"node sync 4", "POST", "/api/nodes/4/sync", "", "", "已入队"},
		{"node check 4", "POST", "/api/nodes/4/check", "", "", "已入队"},
	} {
		t.Run(tc.args, func(t *testing.T) {
			c := commandClient(t, func(w http.ResponseWriter, r *http.Request) {
				body, err := io.ReadAll(r.Body)
				if err != nil || string(body) != tc.body || r.Method != tc.method || r.URL.Path != tc.path {
					t.Errorf("unexpected request %s %s %q (%v)", r.Method, r.URL.Path, body, err)
				}
				io.WriteString(w, tc.response)
			})
			var out bytes.Buffer
			err := runCommand(c, strings.Fields(tc.args), &out)
			if err != nil || !strings.Contains(out.String(), tc.want) {
				t.Fatalf("output %q, error %v", out.String(), err)
			}
		})
	}
}

func TestCommandSubscription(t *testing.T) {
	for _, public := range []string{"https://sub.example:8443", ""} {
		c := commandClient(t, func(w http.ResponseWriter, r *http.Request) {
			switch r.URL.Path {
			case "/api/users":
				io.WriteString(w, `[{"id":1,"token":"wrong"},{"id":2,"enabled":true,"token":"wanted"}]`)
			case "/api/session":
				json.NewEncoder(w).Encode(map[string]string{"public_url": public})
			default:
				t.Errorf("unexpected request %s", r.URL.Path)
			}
		})
		var out bytes.Buffer
		if err := runCommand(c, []string{"user", "subscription", "2"}, &out); err != nil {
			t.Fatal(err)
		}
		base := public
		if base == "" {
			base = c.baseURL
		}
		for _, format := range []string{"clash", "v2rayn"} {
			if !strings.Contains(out.String(), base+"/sub/wanted?format="+format) {
				t.Errorf("unexpected subscription output %q", out.String())
			}
		}
		if strings.Contains(out.String(), "wrong") {
			t.Errorf("printed another account's token")
		}
		for _, id := range []string{"1", "3"} {
			out.Reset()
			if err := runCommand(c, []string{"user", "subscription", id}, &out); err == nil || out.Len() != 0 {
				t.Errorf("disabled/missing account: output %q, error %v", out.String(), err)
			}
		}
	}
}

func TestCommandRejectsInvalidArguments(t *testing.T) {
	c := commandClient(t, func(http.ResponseWriter, *http.Request) { t.Error("unexpected API call") })
	for _, args := range [][]string{
		{}, {"nodes", "extra"}, {"node", "sync", "0"}, {"node", "sync", "1/sub"}, {"node", "unknown", "1"},
		{"user", "disable", "-1"}, {"user", "add", " "}, {"user", "add", "a", "b"},
	} {
		if err := runCommand(c, args, io.Discard); err == nil {
			t.Errorf("accepted %q", args)
		}
	}
}
