package cli

import (
	"errors"
	"fmt"
	"io"
	"net/url"
	"strconv"
	"strings"
	"text/tabwriter"

	"xraypanel/internal/domain"
	"xraypanel/internal/store"
)

const commandHelp = `  status                   检查本机面板是否在线
  nodes                    列出节点、状态和配置版本
  jobs                     查看最近的部署、同步和检测任务
  users                    列出账号 ID、名称和启用状态
  node check ID            提交节点在线检测
  node sync ID             提交当前节点草稿以同步配置
  node provision ID        提交部署，安装并应用当前节点草稿
  user add NAME            创建已启用的账号（名称含空格时加引号）
  user enable ID           启用账号
  user disable ID          停用账号
  user subscription ID     显示该账号的 v2rayN 和 Clash Meta 私有订阅地址`

func runCommand(c *client, args []string, out io.Writer) error {
	if len(args) == 1 {
		switch args[0] {
		case "status":
			var health struct{ OK bool }
			if err := c.request("GET", "/healthz", nil, &health); err != nil {
				return err
			}
			if !health.OK {
				return errors.New("面板健康检查未通过")
			}
			_, err := fmt.Fprintln(out, "面板在线", c.baseURL)
			return err
		case "nodes", "users", "jobs":
			return list(c, args[0], out)
		}
	}
	if len(args) != 3 {
		return errors.New("命令或参数有误，请查看 xray-panel cli help")
	}
	if args[0] == "user" && args[1] == "add" {
		name := strings.TrimSpace(args[2])
		if name == "" {
			return errors.New("请输入账号名称")
		}
		var result struct{ ID int64 }
		if err := c.request("POST", "/api/users", map[string]string{"name": name}, &result); err != nil {
			return err
		}
		_, err := fmt.Fprintf(out, "已创建账号 #%d\n", result.ID)
		return err
	}
	id, err := strconv.ParseInt(args[2], 10, 64)
	if err != nil || id < 1 {
		return errors.New("ID 必须是正整数")
	}
	action := args[1]
	switch args[0] {
	case "node":
		switch action {
		case "check", "sync", "provision":
			if err := c.request("POST", fmt.Sprintf("/api/nodes/%d/%s", id, action), nil, nil); err != nil {
				return err
			}
			_, err = fmt.Fprintf(out, "节点 #%d 的 %s 任务已入队，执行 xray-panel cli jobs 查看结果。\n", id, action)
			return err
		}
	case "user":
		switch action {
		case "subscription":
			return subscription(c, id, out)
		case "enable", "disable":
			enabled := action == "enable"
			if err := c.request("PATCH", fmt.Sprintf("/api/users/%d/enabled", id), map[string]bool{"enabled": enabled}, nil); err != nil {
				return err
			}
			_, err = fmt.Fprintf(out, "账号 #%d %s，节点同步进度可用 xray-panel cli jobs 查看。\n", id, enabledLabel(enabled))
			return err
		}
	}
	return errors.New("未知操作，请查看 xray-panel cli help")
}

func enabledLabel(enabled bool) string {
	if enabled {
		return "已启用"
	}
	return "已停用"
}

// Keep names, remarks and remote errors within a single terminal cell.
func cell(s string) string {
	quoted := strconv.Quote(s)
	return quoted[1 : len(quoted)-1]
}

func list(c *client, resource string, out io.Writer) error {
	table := tabwriter.NewWriter(out, 0, 4, 2, ' ', 0)
	switch resource {
	case "nodes":
		var nodes []domain.Node
		if err := c.request("GET", "/api/nodes", nil, &nodes); err != nil {
			return err
		}
		fmt.Fprintln(table, "ID\t名称\t主机\t状态\t已应用/目标版本\t最近错误")
		for _, n := range nodes {
			fmt.Fprintf(table, "%d\t%s\t%s\t%s\t%d/%d\t%s\n", n.ID, cell(n.Name), cell(n.Host), cell(n.Status), n.AppliedVersion, n.DesiredVersion, cell(n.LastError))
		}
	case "users":
		var users []domain.User
		if err := c.request("GET", "/api/users", nil, &users); err != nil {
			return err
		}
		fmt.Fprintln(table, "ID\t名称\t状态\t备注")
		for _, u := range users {
			fmt.Fprintf(table, "%d\t%s\t%s\t%s\n", u.ID, cell(u.Name), enabledLabel(u.Enabled), cell(u.Remark))
		}
	case "jobs":
		var jobs []store.Job
		if err := c.request("GET", "/api/jobs", nil, &jobs); err != nil {
			return err
		}
		fmt.Fprintln(table, "ID\t节点 ID\t操作\t版本\t状态\t执行次数\t最近错误")
		for _, j := range jobs {
			fmt.Fprintf(table, "%d\t%d\t%s\t%d\t%s\t%d\t%s\n", j.ID, j.NodeID, cell(j.Kind), j.Revision, cell(j.Status), j.Attempts, cell(j.LastError))
		}
	}
	return table.Flush()
}

func subscription(c *client, id int64, out io.Writer) error {
	var users []domain.User
	if err := c.request("GET", "/api/users", nil, &users); err != nil {
		return err
	}
	for _, u := range users {
		if u.ID != id {
			continue
		}
		if !u.Enabled {
			return errors.New("账号已停用，启用后可获取订阅")
		}
		if u.Token == "" {
			return errors.New("账号缺少订阅令牌")
		}
		var session struct {
			PublicURL string `json:"public_url"`
		}
		if err := c.request("GET", "/api/session", nil, &session); err != nil {
			return err
		}
		base := session.PublicURL
		if base == "" {
			base = c.baseURL
			fmt.Fprintln(out, "当前订阅地址仅限本机使用。对外分发请设置 PANEL_SUBSCRIPTION_URL。")
		}
		link := strings.TrimRight(base, "/") + "/sub/" + url.PathEscape(u.Token)
		_, err := fmt.Fprintf(out, "v2rayN      %s?format=v2rayn\nClash Meta  %s?format=clash\n", link, link)
		return err
	}
	return fmt.Errorf("账号 #%d 不存在", id)
}
