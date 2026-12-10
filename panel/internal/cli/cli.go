package cli

import (
	"bufio"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"strings"

	"golang.org/x/term"
)

const usage = `用法：xray-panel cli <命令>

  login 用户名    使用面板管理员账号登录，按提示输入密码
  logout         注销本机 CLI 会话
` + commandHelp

func Run(args []string, in io.Reader, out, stderr io.Writer) error {
	if len(args) == 0 || len(args) == 1 && (args[0] == "--help" || args[0] == "-h" || args[0] == "help") {
		_, err := fmt.Fprintln(out, usage)
		return err
	}
	c, err := newClient(os.Getenv("PANEL_HOST"), os.Getenv("PANEL_PORT"))
	if err != nil {
		return err
	}
	defer c.http.CloseIdleConnections()
	if args[0] == "status" {
		return runCommand(c, args, out)
	}
	path, err := c.sessionPath()
	if err != nil {
		return err
	}
	switch args[0] {
	case "login":
		if len(args) != 2 || strings.TrimSpace(args[1]) == "" {
			return errors.New("用法：xray-panel cli login 用户名")
		}
		password, err := readPassword(in, stderr)
		if err != nil {
			return err
		}
		if err = c.request(http.MethodPost, "/api/login", map[string]string{"username": args[1], "password": password}, nil); err != nil {
			return err
		}
		if err = saveSession(path, c.token); err != nil {
			_ = c.request(http.MethodPost, "/api/logout", nil, nil)
			return fmt.Errorf("无法保存登录会话：%w", err)
		}
		fmt.Fprintln(out, "已登录", c.baseURL)
		return nil
	case "logout":
		if len(args) != 1 {
			return errors.New("用法：xray-panel cli logout")
		}
		if err := logout(c, path); err != nil && !errors.Is(err, os.ErrNotExist) {
			return err
		}
		fmt.Fprintln(out, "已退出 CLI 会话")
		return nil
	default:
		b, err := os.ReadFile(path)
		if err != nil && !errors.Is(err, os.ErrNotExist) {
			return fmt.Errorf("无法读取登录会话：%w", err)
		}
		c.token = string(b)
		return runCommand(c, args, out)
	}
}

func readPassword(in io.Reader, stderr io.Writer) (string, error) {
	if f, ok := in.(*os.File); ok && term.IsTerminal(int(f.Fd())) {
		fmt.Fprint(stderr, "管理员密码：")
		p, err := term.ReadPassword(int(f.Fd()))
		fmt.Fprintln(stderr)
		return string(p), err
	}
	scanner := bufio.NewScanner(in)
	if scanner.Scan() {
		return scanner.Text(), nil
	}
	if err := scanner.Err(); err != nil {
		return "", err
	}
	return "", errors.New("请从标准输入提供管理员密码")
}

func saveSession(path, token string) error {
	dir := filepath.Dir(path)
	if err := os.MkdirAll(dir, 0700); err != nil {
		return err
	}
	f, err := os.CreateTemp(dir, ".login-*") // mode 0600
	if err != nil {
		return err
	}
	defer os.Remove(f.Name())
	_, err = f.WriteString(token)
	if err = errors.Join(err, f.Close()); err != nil {
		return err
	}
	return os.Rename(f.Name(), path)
}

func logout(c *client, path string) error {
	// Detach this session before revoking it so a concurrent login is preserved.
	dir, err := os.MkdirTemp(filepath.Dir(path), ".logout-*")
	if err != nil {
		return err
	}
	defer os.Remove(dir)
	moved := filepath.Join(dir, "session")
	if err := os.Rename(path, moved); err != nil {
		return err
	}
	defer os.Remove(moved)
	b, err := os.ReadFile(moved)
	if err != nil {
		return err
	}
	c.token = string(b)
	if err := c.request(http.MethodPost, "/api/logout", nil, nil); err != nil && !errors.Is(err, errExpired) {
		return fmt.Errorf("已清除本地会话，服务端注销未确认：%w", err)
	}
	return nil
}
