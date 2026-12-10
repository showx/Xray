// Package cli manages a running panel through its loopback HTTP API.
package cli

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"time"
)

const sessionCookie = "panel_session"

var errExpired = errors.New("会话已失效，请重新执行 xray-panel cli login 用户名")

type client struct {
	baseURL string
	http    *http.Client
	token   string
}

func newClient(host, port string) (*client, error) {
	switch host {
	case "", "localhost", "0.0.0.0":
		host = "127.0.0.1"
	case "::":
		host = "::1"
	}
	ip := net.ParseIP(host)
	if !ip.IsLoopback() {
		return nil, errors.New("CLI 需要本机回环地址，请检查 PANEL_HOST")
	}
	if port == "" {
		port = "8080"
	}
	p, err := strconv.ParseUint(port, 10, 16)
	if err != nil || p == 0 {
		return nil, errors.New("PANEL_PORT 需为 1 到 65535 的端口号")
	}
	addr := net.JoinHostPort(ip.String(), strconv.FormatUint(p, 10))
	return &client{
		baseURL: "http://" + addr,
		http: &http.Client{
			Timeout: 15 * time.Second,
			// Credentials are scoped to this exact local listener.
			Transport:     &http.Transport{},
			CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse },
		},
	}, nil
}

func (c *client) sessionPath() (string, error) {
	dir, err := os.UserConfigDir()
	if err != nil {
		return "", err
	}
	addr := strings.TrimPrefix(c.baseURL, "http://")
	return filepath.Join(dir, "xray-panel", "session-"+strings.ReplaceAll(addr, ":", "_")), nil
}

func (c *client) request(method, path string, input, result any) error {
	login := path == "/api/login"
	if !login && path != "/healthz" && c.token == "" {
		return errors.New("请先执行 xray-panel cli login 用户名")
	}
	var body io.Reader
	if input != nil {
		payload, err := json.Marshal(input)
		if err != nil {
			return err
		}
		body = bytes.NewReader(payload)
	}
	req, err := http.NewRequest(method, c.baseURL+path, body)
	if err != nil {
		return err
	}
	if method != http.MethodGet {
		req.Header.Set("Content-Type", "application/json")
	}
	if !login && c.token != "" {
		req.AddCookie(&http.Cookie{Name: sessionCookie, Value: c.token})
	}
	resp, err := c.http.Do(req)
	if err != nil {
		return fmt.Errorf("请求本机面板失败，请检查服务和监听端口：%w", err)
	}
	defer resp.Body.Close()
	if resp.StatusCode == http.StatusUnauthorized && !login {
		return errExpired
	}
	if resp.StatusCode < 200 || resp.StatusCode >= 300 {
		var message struct{ Error string }
		if json.NewDecoder(io.LimitReader(resp.Body, 4096)).Decode(&message) == nil && message.Error != "" {
			return fmt.Errorf("面板返回 HTTP %d：%q", resp.StatusCode, message.Error)
		}
		return fmt.Errorf("面板返回 HTTP %d", resp.StatusCode)
	}
	if login {
		for _, cookie := range resp.Cookies() {
			if cookie.Name == sessionCookie && cookie.Value != "" && cookie.Valid() == nil {
				c.token = cookie.Value
				return nil
			}
		}
		return errors.New("面板未返回登录会话")
	}
	if result != nil {
		if err := json.NewDecoder(resp.Body).Decode(result); err != nil {
			return fmt.Errorf("无法读取面板响应：%w", err)
		}
	}
	return nil
}
