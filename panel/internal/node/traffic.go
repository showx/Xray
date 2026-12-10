package node

import (
	"bytes"
	"context"
	_ "embed"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"regexp"
	"strings"
	"time"

	"xraypanel/internal/domain"
)

//go:embed traffic.sh
var trafficScript string

var invocationID = regexp.MustCompile(`^[0-9a-f]{32}$`)

// ReadTraffic samples a complete set of cumulative counters from one applied core.
// It never requests a reset, so retries can use the same absolute counter values.
func ReadTraffic(ctx context.Context, n domain.Node, core string) (domain.TrafficSnapshot, error) {
	var empty domain.TrafficSnapshot
	if n.ID <= 0 || n.TrafficVersion != 1 || (core != "xray" && core != hy) {
		return empty, errors.New("节点尚未启用该流量采集器")
	}
	ctx, cancel := context.WithTimeout(ctx, 15*time.Second)
	defer cancel()
	client, closeClient, err := dial(ctx, n)
	if err != nil {
		return empty, err
	}
	defer closeClient()
	session, err := client.NewSession()
	if err != nil {
		return empty, err
	}
	defer session.Close()
	session.Stdin = strings.NewReader(strings.ReplaceAll(trafficScript, "\r\n", "\n"))
	session.Stderr = io.Discard
	out, err := session.StdoutPipe()
	if err != nil {
		return empty, err
	}
	command := fmt.Sprintf("flock -s -w 3 /run/lock/xraypanel.lock /bin/bash -s -- %s %d", core, n.ID)
	if err := session.Start(command); err != nil {
		return empty, err
	}
	const maxSample = 16 << 20
	b, err := io.ReadAll(io.LimitReader(out, maxSample+1))
	if err != nil || len(b) > maxSample {
		return empty, errors.New("读取流量计数失败或超过采集上限")
	}
	if err := session.Wait(); err != nil {
		return empty, errors.New("无法读取运行中的节点流量")
	}
	return parseTraffic(core, b)
}

func parseTraffic(core string, data []byte) (domain.TrafficSnapshot, error) {
	var empty domain.TrafficSnapshot
	invalid := errors.New("节点流量响应格式有误")
	epoch, raw, ok := bytes.Cut(data, []byte{'\n'})
	raw = bytes.TrimSpace(raw)
	if !ok || !invocationID.Match(epoch) || len(raw) == 0 || raw[0] != '{' {
		return empty, invalid
	}
	result := domain.TrafficSnapshot{Core: core, Epoch: string(epoch), Counters: make(map[string]domain.TrafficCounter)}
	switch core {
	case "xray":
		var records struct {
			Stat []struct {
				Name  string
				Value json.Number
			}
		}
		if err := json.Unmarshal(raw, &records); err != nil {
			return empty, invalid
		}
		for _, stat := range records.Stat {
			fields := strings.Split(stat.Name, ">>>")
			if len(fields) != 4 || fields[0] != "user" || fields[2] != "traffic" || !uuidPattern.MatchString(fields[1]) {
				continue
			}
			var value int64
			if stat.Value != "" { // protobuf can omit a zero scalar.
				var err error
				value, err = stat.Value.Int64()
				if err != nil || value < 0 {
					return empty, invalid
				}
			}
			counter := result.Counters[fields[1]]
			switch fields[3] {
			case "uplink":
				counter.UploadBytes = value
			case "downlink":
				counter.DownloadBytes = value
			default:
				continue
			}
			result.Counters[fields[1]] = counter
		}
	case hy:
		var records map[string]struct{ Tx, Rx *int64 }
		if err := json.Unmarshal(raw, &records); err != nil {
			return empty, invalid
		}
		for id, stat := range records {
			if !uuidPattern.MatchString(id) {
				continue
			}
			if stat.Tx == nil || stat.Rx == nil || *stat.Tx < 0 || *stat.Rx < 0 {
				return empty, invalid
			}
			result.Counters[id] = domain.TrafficCounter{UploadBytes: *stat.Tx, DownloadBytes: *stat.Rx}
		}
	default:
		return empty, invalid
	}
	return result, nil
}
