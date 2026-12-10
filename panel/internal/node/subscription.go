package node

import (
	"encoding/base64"
	"errors"
	"fmt"
	"net"
	"net/url"
	"strconv"
	"strings"

	"gopkg.in/yaml.v3"
	"xraypanel/internal/domain"
)

func connection(u domain.User, n domain.Node, p string) (string, object, error) {
	port := protoPort(n, p)
	if port < 1 || port > 65535 {
		return "", nil, errors.New("协议端口无效")
	}
	name := fmt.Sprintf("%s [%d] %s", n.Name, n.ID, p)
	link := url.URL{Host: net.JoinHostPort(n.Host, strconv.Itoa(port)), Fragment: name, User: url.User(u.UUID)}
	proxy := object{"server": n.Host, "port": port, "name": name, "udp": true}
	q := url.Values{}
	if p == hy {
		if u.HYPassword == "" {
			return "", nil, errors.New("账号缺少 Hysteria2 凭据")
		}
		link.Scheme = "hysteria2"
		link.Path = "/"
		link.User = url.UserPassword(u.UUID, u.HYPassword)
		proxy["password"] = u.UUID + ":" + u.HYPassword
		proxy["sni"] = n.TLSDomain
		proxy["skip-cert-verify"] = false
		q.Set("sni", n.TLSDomain)
		if n.CertPin != "" {
			q.Set("pinSHA256", n.CertPin)
			proxy["fingerprint"] = n.CertPin
		}
	} else {
		network := "tcp"
		switch p {
		case reality, trojanReality, trojanTLS:
		case ws:
			network = "ws"
			q.Set("path", n.WSPath)
			q.Set("host", n.TLSDomain)
			proxy["ws-opts"] = object{"path": n.WSPath, "headers": object{"Host": n.TLSDomain}}
		case grpc:
			network = "grpc"
			q.Set("serviceName", n.GRPCServiceName)
			proxy["grpc-opts"] = object{"grpc-service-name": n.GRPCServiceName}
		default:
			return "", nil, errors.New("未知的协议")
		}
		proxy["network"] = network
		q.Set("type", network)
		q.Set("fp", "chrome")
		serverName := n.TLSDomain
		proxy["client-fingerprint"] = "chrome"
		if isReality(p) {
			serverName = n.SNI
			q.Set("security", "reality")
			q.Set("pbk", n.PublicKey)
			q.Set("sid", n.ShortID)
			proxy["reality-opts"] = object{"public-key": n.PublicKey, "short-id": n.ShortID}
		} else {
			q.Set("security", "tls")
			proxy["skip-cert-verify"] = false
		}
		q.Set("sni", serverName)
		if p == trojanTLS || p == trojanReality {
			link.Scheme = "trojan"
			proxy["password"] = u.UUID
			proxy["sni"] = serverName
		} else {
			link.Scheme = "vless"
			q.Set("encryption", "none")
			proxy["uuid"] = u.UUID
			proxy["tls"] = true
			proxy["servername"] = serverName
			if p == reality {
				q.Set("flow", "xtls-rprx-vision")
				proxy["flow"] = "xtls-rprx-vision"
			}
		}
	}
	proxy["type"] = link.Scheme
	link.RawQuery = q.Encode()
	return link.String(), proxy, nil
}

type ShareLink struct {
	Protocol string `json:"protocol"`
	Link     string `json:"link"`
}

func ShareLinks(u domain.User, n domain.Node) ([]ShareLink, error) {
	if !u.Enabled {
		return nil, errors.New("账号已停用")
	}
	out := make([]ShareLink, 0, len(n.Protocols))
	for _, p := range n.Protocols {
		link, _, err := connection(u, n, p)
		if err != nil {
			return nil, err
		}
		out = append(out, ShareLink{Protocol: p, Link: link})
	}
	return out, nil
}

// Subscription consumes only the published node snapshots supplied by the store.
func Subscription(format string, user domain.User, nodes []domain.Node) (string, error) {
	if !user.Enabled {
		return "", errors.New("账号已停用")
	}
	links := []string{}
	proxies := []object{}
	names := []string{}
	for _, n := range nodes {
		for _, p := range n.Protocols {
			l, proxy, err := connection(user, n, p)
			if err != nil {
				return "", err
			}
			links = append(links, l)
			proxies = append(proxies, proxy)
			names = append(names, proxy["name"].(string))
		}
	}
	switch strings.ToLower(format) {
	case "", "v2rayn":
		return base64.StdEncoding.EncodeToString([]byte(strings.Join(links, "\n"))), nil
	case "clash", "clashmeta", "meta":
		// Mihomo requires a nonempty selector. Reject traffic until a route is published.
		if len(names) == 0 {
			names = []string{"REJECT"}
		}
		cfg := object{"mixed-port": 7890, "allow-lan": false, "mode": "rule", "log-level": "info", "proxies": proxies,
			"proxy-groups": []object{{"name": "线路选择", "type": "select", "proxies": names}}, "rules": []string{"MATCH,线路选择"}}
		b, err := yaml.Marshal(cfg)
		return string(b), err
	default:
		return "", errors.New("不支持的订阅格式")
	}
}
