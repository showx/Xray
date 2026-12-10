package node

import (
	"bytes"
	"context"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/x509"
	"encoding/json"
	"encoding/pem"
	"math/big"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"testing"
	"time"

	"xraypanel/internal/domain"
)

// Optional interoperability test against locally supplied release binaries.
// Probes use a temporary local socket and loopback listeners.
func TestInstalledCores(t *testing.T) {
	xray, hy2 := os.Getenv("XRAYPANEL_TEST_XRAY"), os.Getenv("XRAYPANEL_TEST_HYSTERIA")
	if xray == "" || hy2 == "" {
		t.Skip("set XRAYPANEL_TEST_XRAY and XRAYPANEL_TEST_HYSTERIA for core validation")
	}
	dir := t.TempDir()
	n := testNode()
	k, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	cert := x509.Certificate{SerialNumber: big.NewInt(17), DNSNames: []string{n.TLSDomain}, NotBefore: time.Now().Add(-time.Hour), NotAfter: time.Now().Add(time.Hour), IPAddresses: []net.IP{net.IPv4(127, 0, 0, 1)}}
	der, err := x509.CreateCertificate(rand.Reader, &cert, &cert, &k.PublicKey, k)
	if err != nil {
		t.Fatal(err)
	}
	keyder, err := x509.MarshalPKCS8PrivateKey(k)
	if err != nil {
		t.Fatal(err)
	}
	cp, kp := filepath.Join(dir, "cert.pem"), filepath.Join(dir, "key.pem")
	write := func(path string, data []byte) {
		t.Helper()
		if e := os.WriteFile(path, data, 0600); e != nil {
			t.Fatal(e)
		}
	}
	write(cp, pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: der}))
	write(kp, pem.EncodeToMemory(&pem.Block{Type: "PRIVATE KEY", Bytes: keyder}))
	if e := prepareKeys(&n); e != nil {
		t.Fatal(e)
	}
	xc, hc, e := configs(n, []domain.User{{Enabled: true, UUID: "f01dd5d2-a134-4a47-a725-0e22e540ff2f", HYPassword: "test"}}, cp, kp)
	if e != nil {
		t.Fatal(e)
	}
	xp, hp := filepath.Join(dir, "xray.json"), filepath.Join(dir, "hy.yaml")
	// Release binaries validate absolute socket paths according to their OS.
	write(xp, bytes.Replace(xc, []byte("/var/lib/xraypanel/stats.sock"), []byte(filepath.ToSlash(filepath.Join(dir, "stats.sock"))), 1))
	write(hp, bytes.Replace(hc, []byte(`"listen": ":443"`), []byte(`"listen": "127.0.0.1:0"`), 1))
	ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
	defer cancel()
	if out, e := exec.CommandContext(ctx, xray, "run", "-test", "-config", xp).CombinedOutput(); e != nil {
		t.Fatalf("Xray config: %v\n%s", e, out)
	}
	// A config syntax check alone succeeds even if the inbound does not
	// support UNIX and no stats socket is created.
	var testConfig object
	if err := json.Unmarshal(xc, &testConfig); err != nil {
		t.Fatal(err)
	}
	inbounds := testConfig["inbounds"].([]any)
	statsInbound := inbounds[len(inbounds)-1].(map[string]any)
	statsInbound["listen"] = filepath.ToSlash(filepath.Join(dir, "stats.sock"))
	testConfig["inbounds"] = []any{statsInbound}
	payload, err := json.Marshal(testConfig)
	if err != nil {
		t.Fatal(err)
	}
	write(xp, payload)
	proc := exec.CommandContext(ctx, xray, "run", "-config", xp)
	if err := proc.Start(); err != nil {
		t.Fatal(err)
	}
	defer func() { proc.Process.Kill(); proc.Wait() }()
	query := exec.CommandContext(ctx, xray, "api", "statsquery", "--server=unix:stats.sock", "-timeout", "4", "-pattern", "user>>>")
	query.Dir = dir
	if out, err := query.CombinedOutput(); err != nil || !json.Valid(bytes.TrimSpace(out)) {
		t.Fatalf("Xray stats API: %v\n%s", err, out)
	}
	ctx, stop := context.WithTimeout(context.Background(), 1500*time.Millisecond)
	defer stop()
	out, _ := exec.CommandContext(ctx, hy2, "server", "-c", hp).CombinedOutput()
	if ctx.Err() != context.DeadlineExceeded || !bytes.Contains(bytes.ToLower(out), []byte("server up and running")) {
		t.Fatalf("Hysteria preflight: %s", out)
	}
}
