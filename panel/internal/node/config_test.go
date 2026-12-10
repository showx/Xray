package node

import (
	"bytes"
	"context"
	"crypto/ecdsa"
	"crypto/ed25519"
	"crypto/elliptic"
	"crypto/rand"
	"encoding/base64"
	"encoding/json"
	"net"
	"net/url"
	"os"
	"os/exec"
	"runtime"
	"slices"
	"strconv"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"golang.org/x/crypto/ssh"
	"gopkg.in/yaml.v3"
	"xraypanel/internal/domain"
)

func testNode() domain.Node {
	return domain.Node{ID: 1, Name: "test", Host: "2001:db8::1", SSHPort: 22, SSHUser: "root", SSHSecret: "test", AuthType: "password",
		SSHFingerprint: "SHA256:" + base64.RawStdEncoding.EncodeToString(make([]byte, 32)), SNI: "example.org", Dest: "example.org:443",
		TLSDomain: "example.org", TLSCertMode: "path", TLSCertPath: "/etc/cert", TLSKeyPath: "/etc/key",
		Protocols: []string{reality, trojanReality, trojanTLS, ws, grpc, hy}, PublicPort: 443, PortTrojanReality: 8443, PortTrojanTLS: 9443, PortVLESSWSTLS: 2083, PortVLESSGRPCTLS: 2053, PortHysteria2: 443, WSPath: "/path?q=1", GRPCServiceName: "grpc"}
}

func TestProtocolConsistency(t *testing.T) {
	n := testNode()
	if e := Validate(n); e != nil {
		t.Fatal(e)
	}
	if e := prepareKeys(&n); e != nil {
		t.Fatal(e)
	}
	key := n.PrivateKey
	if e := prepareKeys(&n); e != nil || n.PrivateKey != key {
		t.Fatal("key was not retained", e)
	}
	u := domain.User{Enabled: true, UUID: "f01dd5d2-a134-4a47-a725-0e22e540ff2f", HYPassword: "secret:with#chars"}
	off := domain.User{UUID: "c21dd5d2-a134-4a47-a725-0e22e540ff2f", HYPassword: "disabled"}
	xc, hc, e := configs(n, []domain.User{u, off}, "/cert", "/key")
	if e != nil {
		t.Fatal(e)
	}
	var config struct{ Inbounds []object }
	if e = json.Unmarshal(xc, &config); e != nil || len(config.Inbounds) != 6 {
		t.Fatal(e)
	}
	apiInbound := config.Inbounds[5]
	if apiInbound["tag"] != "panel-stats" || apiInbound["listen"] != "/var/lib/xraypanel/stats.sock" || apiInbound["port"] != nil {
		t.Fatal("stats API must use a private Unix socket")
	}
	if bytes.Contains(xc, []byte(off.UUID)) || bytes.Contains(hc, []byte(off.UUID)) {
		t.Fatal("disabled user exported")
	}
	var hysteria struct {
		Auth struct {
			Type     string
			Userpass map[string]string
		}
	}
	if e = json.Unmarshal(hc, &hysteria); e != nil || hysteria.Auth.Type != "userpass" || hysteria.Auth.Userpass[u.UUID] != u.HYPassword {
		t.Fatal("Hysteria credentials", e)
	}
	s, e := Subscription("v2rayn", u, []domain.Node{n})
	if e != nil {
		t.Fatal(e)
	}
	b, e := base64.StdEncoding.DecodeString(s)
	if e != nil {
		t.Fatal(e)
	}
	links := strings.Split(string(b), "\n")
	if len(links) != 6 {
		t.Fatalf("expected 6 links, got %d", len(links))
	}
	for _, l := range links {
		uri, e := url.Parse(l)
		if e != nil || uri.Hostname() != n.Host || uri.Query().Get("insecure") == "1" {
			t.Fatal("bad link", e)
		}
		if uri.Scheme == "hysteria2" {
			v, _ := uri.User.Password()
			if v != u.HYPassword || uri.User.Username() != u.UUID {
				t.Fatal("wrong HY2 identity")
			}
		}
	}
	s, e = Subscription("clash", u, []domain.Node{n})
	if e != nil {
		t.Fatal(e)
	}
	var out struct{ Proxies []object }
	if e = yaml.Unmarshal([]byte(s), &out); e != nil || len(out.Proxies) != 6 {
		t.Fatal(e)
	}
	n.PortVLESSWSTLS = n.PublicPort
	if e = Validate(n); e == nil {
		t.Fatal("WS TCP port collision was not rejected")
	}
}

func TestClashSubscriptionSelector(t *testing.T) {
	n := testNode()
	n.Protocols = []string{trojanTLS}
	u := domain.User{Enabled: true, UUID: "f01dd5d2-a134-4a47-a725-0e22e540ff2f"}
	for _, tc := range []struct {
		name   string
		nodes  []domain.Node
		choice string
	}{
		{"empty", nil, "REJECT"},
		{"published", []domain.Node{n}, "test [1] " + trojanTLS},
	} {
		t.Run(tc.name, func(t *testing.T) {
			data, err := Subscription("clash", u, tc.nodes)
			if err != nil {
				t.Fatal(err)
			}
			var config struct {
				Groups []struct {
					Name    string
					Proxies []string
				} `yaml:"proxy-groups"`
				Rules []string
			}
			if err := yaml.Unmarshal([]byte(data), &config); err != nil {
				t.Fatal(err)
			}
			if len(config.Groups) != 1 || !slices.Equal(config.Groups[0].Proxies, []string{tc.choice}) {
				t.Fatalf("unexpected proxy groups: %+v", config.Groups)
			}
			if !slices.Equal(config.Rules, []string{"MATCH," + config.Groups[0].Name}) {
				t.Fatalf("unexpected rules: %v", config.Rules)
			}
		})
	}
}

func TestSSHHostKeyAndAlternateAlgorithm(t *testing.T) {
	_, private, _ := ed25519.GenerateKey(rand.Reader)
	ed, err := ssh.NewSignerFromKey(private)
	if err != nil {
		t.Fatal(err)
	}
	ecPrivate, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	ec, err := ssh.NewSignerFromKey(ecPrivate)
	if err != nil {
		t.Fatal(err)
	}
	var auths atomic.Int32
	server := ssh.ServerConfig{PasswordCallback: func(ssh.ConnMetadata, []byte) (*ssh.Permissions, error) { auths.Add(1); return nil, nil }}
	server.AddHostKey(ed)
	server.AddHostKey(ec)
	l, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer l.Close()
	go func() {
		for {
			c, e := l.Accept()
			if e != nil {
				return
			}
			go func() {
				defer c.Close()
				conn, _, _, e := ssh.NewServerConn(c, &server)
				if e == nil {
					conn.Close()
				}
			}()
		}
	}()
	n := testNode()
	n.Host = "127.0.0.1"
	_, port, _ := net.SplitHostPort(l.Addr().String())
	n.SSHPort, _ = strconv.Atoi(port)
	ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
	defer cancel()
	if _, _, e := dial(ctx, n); e == nil || auths.Load() != 0 {
		t.Fatal("untrusted key used for authentication")
	}
	n.SSHFingerprint = ssh.FingerprintSHA256(ec.PublicKey())
	_, close, e := dial(ctx, n)
	if e != nil {
		t.Fatal(e)
	}
	close()
	if auths.Load() != 1 {
		t.Fatal("alternate verified key not used")
	}
}

func TestReleaseRollbackAndRetirement(t *testing.T) {
	bash := os.Getenv("XRAYPANEL_TEST_BASH")
	if bash == "" {
		if runtime.GOOS == "windows" {
			t.Skip("set XRAYPANEL_TEST_BASH to Git Bash on Windows")
		}
		bash = "bash"
	}
	cmd := exec.Command(bash, "testdata/transactions.sh")
	if out, e := cmd.CombinedOutput(); e != nil {
		t.Fatalf("transaction checks: %v\n%s", e, out)
	}
}
