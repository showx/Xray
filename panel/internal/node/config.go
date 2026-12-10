// Package node renders per-account connections and applies verified configurations over SSH.
package node

import (
	"crypto/ecdh"
	"crypto/rand"
	"crypto/tls"
	"crypto/x509"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"net"
	"path"
	"regexp"
	"strconv"
	"strings"
	"time"

	"golang.org/x/crypto/ssh"
	"xraypanel/internal/domain"
)

type object = map[string]any

const (
	reality       = "vless_reality"
	trojanReality = "trojan_reality"
	trojanTLS     = "trojan_tls"
	ws            = "vless_ws_tls"
	grpc          = "vless_grpc_tls"
	hy            = "hysteria2"
	certFile      = "/usr/local/etc/xray/panel-cert.pem"
	keyFile       = "/usr/local/etc/xray/panel-key.pem"
)

var label = regexp.MustCompile(`^[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?$`)
var unixUser = regexp.MustCompile(`^[a-zA-Z_][a-zA-Z0-9_.-]{0,31}$`)
var uuidPattern = regexp.MustCompile(`(?i)^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$`)
var safePath = regexp.MustCompile(`^/[a-zA-Z0-9_./+-]+$`)

func hostname(s string) bool {
	if net.ParseIP(s) != nil {
		return true
	}
	if s == "" || len(s) > 253 {
		return false
	}
	for _, part := range strings.Split(s, ".") {
		if !label.MatchString(part) {
			return false
		}
	}
	return true
}

func protoPort(n domain.Node, p string) int {
	switch p {
	case reality:
		return n.PublicPort
	case trojanReality:
		return n.PortTrojanReality
	case trojanTLS:
		return n.PortTrojanTLS
	case ws:
		return n.PortVLESSWSTLS
	case grpc:
		return n.PortVLESSGRPCTLS
	case hy:
		return n.PortHysteria2
	}
	return 0
}

func isReality(p string) bool { return p == reality || p == trojanReality }
func validateSSH(n domain.Node) error {
	if !hostname(n.Host) || !unixUser.MatchString(n.SSHUser) || n.SSHPort < 1 || n.SSHPort > 65535 {
		return errors.New("请检查节点主机名、SSH 用户和端口")
	}
	prefix := "SHA256:"
	b, err := base64.RawStdEncoding.DecodeString(strings.TrimPrefix(n.SSHFingerprint, prefix))
	if !strings.HasPrefix(n.SSHFingerprint, prefix) || err != nil || len(b) != 32 {
		return errors.New("需要从可信渠道核实的 OpenSSH SHA256 主机指纹")
	}
	if n.SSHSecret == "" {
		return errors.New("缺少 SSH 凭据")
	}
	switch n.AuthType {
	case "password":
	case "key":
		if _, err := ssh.ParsePrivateKey([]byte(n.SSHSecret)); err != nil {
			return errors.New("SSH 私钥无效或需要解锁")
		}
	default:
		return errors.New("不支持的 SSH 认证方式")
	}
	return nil
}

func Validate(n domain.Node) error {
	if err := validateSSH(n); err != nil {
		return err
	}
	if strings.TrimSpace(n.Name) == "" || len(n.Protocols) == 0 {
		return errors.New("请填写节点名称并选择协议")
	}
	tcpPorts := map[int]bool{n.SSHPort: true}
	protocols := map[string]bool{}
	needsTLS := false
	for _, p := range n.Protocols {
		port := protoPort(n, p)
		if port < 1 || port > 65535 || protocols[p] {
			return fmt.Errorf("协议或端口无效 (%s)", p)
		}
		protocols[p] = true
		if p != hy {
			if tcpPorts[port] {
				return fmt.Errorf("TCP 端口 %d 重复或与 SSH 冲突", port)
			}
			tcpPorts[port] = true
		}
		if isReality(p) {
			h, s, err := net.SplitHostPort(n.Dest)
			pn, e := strconv.Atoi(s)
			if err != nil || e != nil || pn < 1 || pn > 65535 || !hostname(h) || !hostname(n.SNI) {
				return errors.New("Reality 需要有效的 SNI 和目标 host:port")
			}
		} else {
			needsTLS = true
		}
	}
	if protocols[ws] && (!strings.HasPrefix(n.WSPath, "/") || strings.ContainsAny(n.WSPath, "\r\n")) {
		return errors.New("WebSocket 路径必须以 / 开头")
	}
	if protocols[grpc] && (n.GRPCServiceName == "" || strings.ContainsAny(n.GRPCServiceName, "\r\n")) {
		return errors.New("gRPC serviceName 无效")
	}
	if !needsTLS {
		return nil
	}
	if !hostname(n.TLSDomain) {
		return errors.New("TLS 与 Hysteria2 需要与证书匹配的域名")
	}
	switch n.TLSCertMode {
	case "path":
		for _, p := range []string{n.TLSCertPath, n.TLSKeyPath} {
			if !safePath.MatchString(p) || path.Clean(p) != p || p == "/" {
				return errors.New("远程证书路径需为规范的绝对路径")
			}
		}
		if n.TLSCertPath == n.TLSKeyPath {
			return errors.New("证书与私钥路径必须不同")
		}
	case "paste":
		pair, err := tls.X509KeyPair([]byte(n.TLSCertPEM), []byte(n.TLSKeyPEM))
		if err != nil {
			return errors.New("证书与私钥无效或不匹配")
		}
		leaf, err := x509.ParseCertificate(pair.Certificate[0])
		if err != nil || leaf.VerifyHostname(n.TLSDomain) != nil || time.Now().Before(leaf.NotBefore) || !time.Now().Before(leaf.NotAfter) {
			return errors.New("证书域名或有效期不匹配")
		}
	default:
		return errors.New("请选择证书来源")
	}
	return nil
}

func prepareKeys(n *domain.Node) error {
	for _, p := range n.Protocols {
		if !isReality(p) {
			continue
		}
		var k *ecdh.PrivateKey
		var err error
		if n.PrivateKey == "" {
			if n.PublicKey != "" || n.ShortID != "" {
				return errors.New("Reality 私钥缺失，请恢复原有密钥")
			}
			k, err = ecdh.X25519().GenerateKey(rand.Reader)
		} else {
			var raw []byte
			raw, err = base64.RawURLEncoding.DecodeString(n.PrivateKey)
			if err == nil {
				k, err = ecdh.X25519().NewPrivateKey(raw)
			}
		}
		if err != nil {
			return errors.New("Reality 私钥无效")
		}
		pub := base64.RawURLEncoding.EncodeToString(k.PublicKey().Bytes())
		if n.PublicKey != "" && n.PublicKey != pub {
			return errors.New("Reality 密钥对不匹配")
		}
		n.PrivateKey = base64.RawURLEncoding.EncodeToString(k.Bytes())
		n.PublicKey = pub
		if n.ShortID == "" {
			var b [8]byte
			if _, err := rand.Read(b[:]); err != nil {
				return err
			}
			n.ShortID = hex.EncodeToString(b[:])
		}
		short, e := hex.DecodeString(n.ShortID)
		if e != nil || len(short) > 8 {
			return errors.New("Reality short ID 无效")
		}
		return nil
	}
	return nil
}

func certPaths(n domain.Node) (string, string) {
	if n.TLSCertMode == "path" {
		return n.TLSCertPath, n.TLSKeyPath
	}
	return certFile, keyFile
}

func configs(n domain.Node, users []domain.User, cert, key string) ([]byte, []byte, error) {
	active := []domain.User{}
	for _, u := range users {
		if !u.Enabled {
			continue
		}
		if !uuidPattern.MatchString(u.UUID) {
			return nil, nil, errors.New("存在格式错误的用户 UUID")
		}
		active = append(active, u)
	}
	var hc, xc []byte
	in := []object{}
	for _, p := range n.Protocols {
		port := protoPort(n, p)
		if p == hy {
			pairs := map[string]string{}
			for _, u := range active {
				if u.HYPassword == "" {
					return nil, nil, errors.New("账号缺少 Hysteria2 密码")
				}
				pairs[u.UUID] = u.HYPassword
			}
			// Hysteria requires at least one entry. Use a never-issued random credential for an empty user list.
			if len(pairs) == 0 {
				var b [32]byte
				if _, err := rand.Read(b[:]); err != nil {
					return nil, nil, err
				}
				pairs["_unissued"] = hex.EncodeToString(b[:])
			}
			cfg := object{
				"listen": fmt.Sprintf(":%d", port), "tls": object{"cert": cert, "key": key},
				"auth": object{"type": "userpass", "userpass": pairs},
				// apply.sh supplies the node's secret before publication. The kernel
				// picks a free loopback port for both the live and preflight servers.
				"trafficStats": object{"listen": "127.0.0.1:0", "secret": "PANEL_STATS_SECRET"},
			}
			hc, _ = json.MarshalIndent(cfg, "", "  ")
			continue
		}
		proto := "vless"
		if p == trojanReality || p == trojanTLS {
			proto = "trojan"
		}
		clients := []object{}
		for _, u := range active {
			c := object{"email": u.UUID}
			if proto == "vless" {
				c["id"] = u.UUID
			} else {
				c["password"] = u.UUID
			}
			if p == reality {
				c["flow"] = "xtls-rprx-vision"
			}
			clients = append(clients, c)
		}
		st := object{"network": "tcp"}
		if isReality(p) {
			st["security"] = "reality"
			st["realitySettings"] = object{"target": n.Dest, "serverNames": []string{n.SNI}, "privateKey": n.PrivateKey, "shortIds": []string{n.ShortID}}
		} else {
			st["security"] = "tls"
			st["tlsSettings"] = object{"certificates": []object{{"certificateFile": cert, "keyFile": key}}}
		}
		switch p {
		case ws:
			st["network"] = "ws"
			st["wsSettings"] = object{"path": n.WSPath}
		case grpc:
			st["network"] = "grpc"
			st["grpcSettings"] = object{"serviceName": n.GRPCServiceName}
		}
		settings := object{"clients": clients}
		if proto == "vless" {
			settings["decryption"] = "none"
		}
		in = append(in, object{"tag": p, "listen": "0.0.0.0", "port": port, "protocol": proto, "settings": settings, "streamSettings": st})
	}
	if len(in) > 0 {
		const tag = "panel-stats"
		in = append(in, object{
			"tag": tag, "listen": "/var/lib/xraypanel/stats.sock", "protocol": "dokodemo-door",
			// Unix sockets have no destination port to infer. Supply a nominal
			// destination; the inbound-tag rule sends it to the gRPC service.
			"settings": object{"address": "127.0.0.1", "port": 1, "network": "unix"},
		})
		xc, _ = json.MarshalIndent(object{
			"log": object{"loglevel": "warning"}, "inbounds": in,
			"outbounds": []object{{"protocol": "freedom", "tag": "direct"}},
			"api":       object{"tag": tag, "services": []string{"StatsService"}},
			"routing":   object{"rules": []object{{"type": "field", "inboundTag": []string{tag}, "outboundTag": tag}}},
			"stats":     object{},
			"policy":    object{"levels": object{"0": object{"statsUserUplink": true, "statsUserDownlink": true}}},
		}, "", "  ")
	}
	return xc, hc, nil
}
