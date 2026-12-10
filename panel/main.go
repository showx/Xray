package main

import (
	"context"
	"crypto/rand"
	"embed"
	"encoding/base64"
	"errors"
	"fmt"
	"io/fs"
	"log"
	"net"
	"net/http"
	"net/url"
	"os"
	"os/signal"
	"strings"
	"sync"
	"syscall"
	"time"

	"xraypanel/internal/cli"
	"xraypanel/internal/httpapi"
	"xraypanel/internal/store"
	"xraypanel/internal/worker"
)

//go:embed web/dist/index.html web/dist/assets
var assets embed.FS

func env(key, fallback string) string {
	if v := os.Getenv(key); v != "" {
		return v
	}
	return fallback
}

func configuredOrigin(key string) (string, error) {
	raw := os.Getenv(key)
	if raw == "" {
		return "", nil
	}
	origin := strings.TrimRight(raw, "/")
	u, err := url.Parse(origin)
	if err != nil || u.Scheme != "https" || u.Hostname() == "" || u.Path != "" || u.User != nil || strings.ContainsAny(raw, "?#") {
		return "", fmt.Errorf("%s 必须是 HTTPS 站点根地址", key)
	}
	return origin, nil
}

func run() error {
	host := env("PANEL_HOST", "127.0.0.1")
	addr := net.JoinHostPort(host, env("PANEL_PORT", "8080"))
	origin, err := configuredOrigin("PANEL_PUBLIC_URL")
	if err != nil {
		return err
	}
	subscriptionOrigin, err := configuredOrigin("PANEL_SUBSCRIPTION_URL")
	if err != nil {
		return err
	}
	if ip := net.ParseIP(host); origin == "" && host != "localhost" && (ip == nil || !ip.IsLoopback()) {
		return errors.New("监听非回环地址需要设置反向代理的 HTTPS 地址 PANEL_PUBLIC_URL")
	}
	listener, err := net.Listen("tcp", addr)
	if err != nil {
		return err
	}
	defer listener.Close()
	db, err := store.Open(env("PANEL_DATA_DIR", "data"))
	if err != nil {
		return err
	}
	defer db.Close()
	exists, err := db.AdminExists()
	if err != nil {
		return err
	}
	var token string
	if !exists {
		var random [32]byte
		if _, err = rand.Read(random[:]); err != nil {
			return err
		}
		token = base64.RawURLEncoding.EncodeToString(random[:])
		log.Printf("首次创建管理员使用本次启动令牌 %s", token)
	}
	ui, err := fs.Sub(assets, "web/dist")
	if err != nil {
		return err
	}
	h := httpapi.Handler(db, ui, token, origin, subscriptionOrigin)
	httpd := &http.Server{Handler: h, ReadHeaderTimeout: 5 * time.Second, ReadTimeout: 20 * time.Second, WriteTimeout: 30 * time.Second, IdleTimeout: 60 * time.Second, MaxHeaderBytes: 32768}
	ctx, cancel := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer cancel()
	var wg sync.WaitGroup
	var traffic worker.Traffic
	wg.Go(func() { traffic.Run(ctx, db) })
	for range 3 {
		wg.Add(1)
		go func() { defer wg.Done(); worker.Run(ctx, db, &traffic) }()
	}
	done := make(chan error, 1)
	go func() { done <- httpd.Serve(listener) }()
	log.Printf("面板已监听 %s", listener.Addr())
	select {
	case <-ctx.Done():
	case err = <-done:
	}
	cancel()
	shutdown, stop := context.WithTimeout(context.Background(), 10*time.Second)
	defer stop()
	_ = httpd.Shutdown(shutdown)
	wg.Wait()
	if err != nil && !errors.Is(err, http.ErrServerClosed) {
		return fmt.Errorf("HTTP: %w", err)
	}
	return nil
}
func main() {
	if len(os.Args) > 1 {
		switch os.Args[1] {
		case "cli":
			if err := cli.Run(os.Args[2:], os.Stdin, os.Stdout, os.Stderr); err != nil {
				fmt.Fprintln(os.Stderr, err)
				os.Exit(1)
			}
		case "-h", "--help", "help":
			fmt.Println("xray-panel 启动面板服务；xray-panel cli --help 查看服务器本机管理命令。")
		default:
			fmt.Fprintln(os.Stderr, "未知命令，请运行 xray-panel --help")
			os.Exit(2)
		}
		return
	}
	if err := run(); err != nil {
		log.Fatal(err)
	}
}
