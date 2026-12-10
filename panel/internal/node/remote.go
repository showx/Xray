package node

import (
	"archive/tar"
	"bytes"
	"context"
	"crypto/subtle"
	_ "embed"
	"errors"
	"fmt"
	"io"
	"net"
	"sort"
	"strconv"
	"strings"
	"time"

	"golang.org/x/crypto/ssh"
	"xraypanel/internal/domain"
)

//go:embed apply.sh
var applyScript []byte

func dial(ctx context.Context, n domain.Node) (*ssh.Client, func(), error) {
	if err := validateSSH(n); err != nil {
		return nil, nil, err
	}
	auth := ssh.Password(n.SSHSecret)
	if n.AuthType == "key" {
		k, err := ssh.ParsePrivateKey([]byte(n.SSHSecret))
		if err != nil {
			return nil, nil, errors.New("私钥解析失败")
		}
		auth = ssh.PublicKeys(k)
	}
	var rejected string
	cfg := ssh.ClientConfig{User: n.SSHUser, Auth: []ssh.AuthMethod{auth}, HostKeyAlgorithms: []string{
		ssh.KeyAlgoED25519, ssh.KeyAlgoECDSA256, ssh.KeyAlgoECDSA384, ssh.KeyAlgoECDSA521,
		ssh.KeyAlgoRSASHA512, ssh.KeyAlgoRSASHA256,
	}, HostKeyCallback: func(_ string, _ net.Addr, key ssh.PublicKey) error {
		if subtle.ConstantTimeCompare([]byte(ssh.FingerprintSHA256(key)), []byte(n.SSHFingerprint)) != 1 {
			rejected = key.Type()
			return errors.New("主机指纹与已登记指纹不一致")
		}
		return nil
	}}
	addr := net.JoinHostPort(n.Host, strconv.Itoa(n.SSHPort))
	for len(cfg.HostKeyAlgorithms) > 0 {
		rejected = ""
		c, close, err := dialOnce(ctx, addr, &cfg)
		if err == nil || rejected == "" {
			return c, close, err
		}
		// A server can advertise several host keys. Retry only after an untrusted
		// key was rejected before user authentication, excluding that key family.
		remaining := []string{}
		for _, a := range cfg.HostKeyAlgorithms {
			if a == rejected || (rejected == ssh.KeyAlgoRSA && (a == ssh.KeyAlgoRSASHA256 || a == ssh.KeyAlgoRSASHA512)) {
				continue
			}
			remaining = append(remaining, a)
		}
		if len(remaining) == len(cfg.HostKeyAlgorithms) {
			return nil, nil, err
		}
		cfg.HostKeyAlgorithms = remaining
	}
	return nil, nil, errors.New("没有与登记指纹匹配的 SSH 主机密钥")
}

func dialOnce(ctx context.Context, addr string, cfg *ssh.ClientConfig) (*ssh.Client, func(), error) {
	d := net.Dialer{Timeout: 10 * time.Second}
	conn, err := d.DialContext(ctx, "tcp", addr)
	if err != nil {
		return nil, nil, err
	}
	stop := context.AfterFunc(ctx, func() { conn.Close() })
	conn.SetDeadline(time.Now().Add(15 * time.Second))
	sc, ch, req, err := ssh.NewClientConn(conn, addr, cfg)
	if err != nil {
		stop()
		conn.Close()
		return nil, nil, err
	}
	conn.SetDeadline(time.Time{})
	c := ssh.NewClient(sc, ch, req)
	return c, func() { stop(); c.Close() }, nil
}

// Relay only short, deliberately emitted status codes. Remote programs may print secrets.
type limitedOutput struct{ data bytes.Buffer }

func (b *limitedOutput) Write(p []byte) (int, error) {
	n := len(p)
	if room := 1024 - b.data.Len(); room > 0 {
		if room < n {
			p = p[:room]
		}
		b.data.Write(p)
	}
	return n, nil
}

func run(client *ssh.Client, command string, input io.Reader) error {
	session, err := client.NewSession()
	if err != nil {
		return err
	}
	defer session.Close()
	var status limitedOutput
	session.Stdin = input
	session.Stdout = &status
	session.Stderr = io.Discard
	if err = session.Run(command); err != nil {
		var messages []string
		for _, line := range strings.Split(status.data.String(), "\n") {
			if strings.HasPrefix(line, "PANEL_ERROR ") {
				switch msg := strings.TrimPrefix(line, "PANEL_ERROR "); msg {
				case "root required", "unmanaged service", "unmanaged config", "missing executable", "binary download or checksum failed", "TLS preflight failed", "Xray preflight failed", "Hysteria preflight failed", "service health check failed", "rollback failed", "rollback completed", "remote lock unavailable", "remote preflight failed":
					messages = append(messages, msg)
				}
			}
		}
		if len(messages) > 0 {
			return fmt.Errorf("远程操作失败 (%s)", strings.Join(messages, ", "))
		}
		return fmt.Errorf("远程命令失败（请查看节点 systemd 日志）: %w", err)
	}
	return nil
}

func bundle(files map[string][]byte) (io.Reader, error) {
	var b bytes.Buffer
	t := tar.NewWriter(&b)
	keys := make([]string, 0, len(files))
	for k := range files {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	for _, k := range keys {
		v := files[k]
		err := t.WriteHeader(&tar.Header{Name: k, Mode: 0600, Size: int64(len(v))})
		if err != nil {
			return nil, err
		}
		if _, err = t.Write(v); err != nil {
			return nil, err
		}
	}
	if err := t.Close(); err != nil {
		return nil, err
	}
	return &b, nil
}

const applyCommand = `set -eu
umask 077
[ "$(id -u)" = 0 ] || { echo 'PANEL_ERROR root required'; exit 1; }
install -d -m 0700 /var/lib/xraypanel
stage=$(mktemp -d /var/lib/xraypanel/apply.XXXXXXXX)
trap 'if [ ! -f "$stage/retain" ]; then rm -rf -- "$stage"; fi' EXIT
cd "$stage"
tar --no-same-owner -xf -
/bin/bash ./apply.sh`

func execute(ctx context.Context, n domain.Node, files map[string][]byte) error {
	files["node-id"] = []byte(strconv.FormatInt(n.ID, 10))
	files["apply.sh"] = []byte(strings.ReplaceAll(string(applyScript), "\r\n", "\n"))
	data, err := bundle(files)
	if err != nil {
		return err
	}
	client, close, err := dial(ctx, n)
	if err != nil {
		return err
	}
	defer close()
	return run(client, applyCommand, data)
}

func Apply(ctx context.Context, n domain.Node, users []domain.User, provision bool) (domain.Node, error) {
	ctx, cancel := context.WithTimeout(ctx, 6*time.Minute)
	defer cancel()
	if err := Validate(n); err != nil {
		return n, err
	}
	if err := prepareKeys(&n); err != nil {
		return n, err
	}
	cert, key := certPaths(n)
	xc, hc, err := configs(n, users, cert, key)
	if err != nil {
		return n, err
	}
	files := map[string][]byte{"traffic.sh": []byte(strings.ReplaceAll(trafficScript, "\r\n", "\n"))}
	if provision {
		files["provision"] = nil
	}
	if len(xc) > 0 {
		files["xray.json"] = xc
	}
	if len(hc) > 0 {
		files["hy.yaml"] = hc
	}
	hasTLS := false
	var ports []string
	for _, p := range n.Protocols {
		if !isReality(p) {
			hasTLS = true
		}
		transport := "tcp"
		service := "xray"
		if p == hy {
			transport = "udp"
			service = "hysteria-server"
		}
		ports = append(ports, fmt.Sprintf("%s %s %d", service, transport, protoPort(n, p)))
	}
	files["ports"] = []byte(strings.Join(ports, "\n") + "\n")
	testCert, testKey := cert, key
	if hasTLS {
		files["domain"] = []byte(n.TLSDomain)
		if net.ParseIP(n.TLSDomain) != nil {
			files["ip"] = nil
		}
		if n.TLSCertMode == "paste" {
			files["cert.pem"] = []byte(n.TLSCertPEM)
			files["key.pem"] = []byte(n.TLSKeyPEM)
			testCert = "./cert.pem"
			testKey = "./key.pem"
		}
		files["testcert"] = []byte(testCert)
		files["testkey"] = []byte(testKey)
	}
	tx, th, err := configs(n, users, testCert, testKey)
	if err != nil {
		return n, err
	}
	if len(tx) > 0 {
		files["test-xray.json"] = tx
	}
	if len(th) > 0 {
		// Use the real candidate with a kernel-assigned port for the preflight process.
		files["test-hy.yaml"] = bytes.Replace(th, []byte(fmt.Sprintf(`"listen": ":%d"`, n.PortHysteria2)), []byte(`"listen": "127.0.0.1:0"`), 1)
	}
	// Managed TLS always uses normal CA verification; clear an older self-signed pin.
	n.CertPin = ""
	if err := execute(ctx, n, files); err != nil {
		return n, err
	}
	n.TrafficVersion = 1
	return n, nil
}

func Retire(ctx context.Context, n domain.Node) error {
	ctx, cancel := context.WithTimeout(ctx, 45*time.Second)
	defer cancel()
	files := map[string][]byte{"retire": nil, "ports": nil}
	for _, p := range n.Protocols {
		if p == hy {
			files["retire-hysteria-server"] = nil
		} else {
			files["retire-xray"] = nil
		}
	}
	return execute(ctx, n, files)
}

func Check(ctx context.Context, n domain.Node) error {
	ctx, cancel := context.WithTimeout(ctx, 40*time.Second)
	defer cancel()
	var ports []string
	for _, p := range n.Protocols {
		port := protoPort(n, p)
		if port < 1 || port > 65535 {
			return errors.New("检测端口无效")
		}
		svc, netw := "xray", "tcp"
		if p == hy {
			svc, netw = "hysteria-server", "udp"
		}
		ports = append(ports, fmt.Sprintf("%s %s %d", svc, netw, port))
	}
	if len(ports) == 0 {
		return errors.New("节点无协议")
	}
	err := execute(ctx, n, map[string][]byte{"check": nil, "ports": []byte(strings.Join(ports, "\n") + "\n")})
	if err != nil {
		return err
	}
	for _, p := range n.Protocols {
		if p == hy {
			continue
		}
		d := net.Dialer{Timeout: 4 * time.Second}
		c, err := d.DialContext(ctx, "tcp", net.JoinHostPort(n.Host, strconv.Itoa(protoPort(n, p))))
		if err != nil {
			return fmt.Errorf("%s TCP 端口从面板不可达: %w", p, err)
		}
		c.Close()
	}
	return nil
}
