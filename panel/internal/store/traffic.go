package store

import (
	"database/sql"
	"errors"
	"fmt"
	"time"

	"xraypanel/internal/domain"
)

const appliedNodesSQL = "SELECT id,applied,desired_version,applied_version,status,last_error FROM go_nodes WHERE applied<>''"

func (s *Store) TrafficNodes() ([]Node, error) {
	rows, err := s.db.Query(appliedNodesSQL + " ORDER BY id")
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var nodes []Node
	for rows.Next() {
		n, err := s.readNode(rows)
		if err != nil {
			return nil, err
		}
		if n.TrafficVersion >= 1 {
			nodes = append(nodes, n)
		}
	}
	return nodes, rows.Err()
}

func (s *Store) TrafficNode(id int64) (Node, error) {
	n, err := s.readNode(s.db.QueryRow(appliedNodesSQL+" AND id=?", id))
	if err == nil && n.TrafficVersion < 1 {
		return Node{}, sql.ErrNoRows
	}
	return n, err
}

// RecordTraffic commits deltas and their matching checkpoints together. observedAt
// is the start of the read, so older attempts cannot undo a newer accepted sample.
func (s *Store) RecordTraffic(nodeID, appliedVersion int64, observedAt time.Time, sample domain.TrafficSnapshot) error {
	if (sample.Core != "xray" && sample.Core != "hysteria2") || sample.Epoch == "" || observedAt.UnixNano() <= 0 {
		return fmt.Errorf("%w：流量采样来源或时间无效", ErrInvalid)
	}
	counters := make(map[string]domain.TrafficCounter, len(sample.Counters))
	for uuid, counter := range sample.Counters {
		if counter.UploadBytes < 0 || counter.DownloadBytes < 0 {
			return fmt.Errorf("%w：流量计数不能为负", ErrInvalid)
		}
		counters[string(digest(uuid))] = counter
	}
	return s.transaction(func(tx *sql.Tx) error {
		var current int64
		if err := tx.QueryRow("SELECT applied_version FROM go_nodes WHERE id=? AND applied<>''", nodeID).Scan(&current); err != nil {
			return err
		}
		if current != appliedVersion {
			return fmt.Errorf("%w：节点已应用新的配置", ErrConflict)
		}
		var lastEpoch string
		var lastSample int64
		err := tx.QueryRow("SELECT epoch,observed_ns FROM go_traffic_samples WHERE node_id=? AND core=?", nodeID, sample.Core).Scan(&lastEpoch, &lastSample)
		if err != nil && !errors.Is(err, sql.ErrNoRows) {
			return err
		}
		if lastSample >= observedAt.UnixNano() {
			return nil
		}
		if lastEpoch != "" && lastEpoch != sample.Epoch {
			if _, err := tx.Exec("DELETE FROM go_traffic_readings WHERE node_id=? AND core=?", nodeID, sample.Core); err != nil {
				return err
			}
		}
		_, err = tx.Exec(`INSERT INTO go_traffic_samples(node_id,core,epoch,observed_ns) VALUES(?,?,?,?)
			ON CONFLICT(node_id,core) DO UPDATE SET epoch=excluded.epoch,observed_ns=excluded.observed_ns`,
			nodeID, sample.Core, sample.Epoch, observedAt.UnixNano())
		if err != nil {
			return err
		}
		// A healthy, empty response is a valid observation of idle deployed users.
		_, err = tx.Exec(`INSERT INTO go_user_traffic(user_id,up,down,sampled_at)
			SELECT user_id,0,0,? FROM go_traffic_members WHERE node_id=?
			ON CONFLICT(user_id) DO UPDATE SET sampled_at=MAX(sampled_at,excluded.sampled_at)`, observedAt.Unix(), nodeID)
		if err != nil || len(counters) == 0 {
			return err
		}
		return applyReadings(tx, nodeID, sample.Core, counters)
	})
}

func counterDelta(previous, current int64) int64 {
	if current < previous {
		// An explicitly cleared individual counter can restart within a process epoch.
		return current
	}
	return current - previous
}

func applyReadings(tx *sql.Tx, nodeID int64, core string, counters map[string]domain.TrafficCounter) error {
	rows, err := tx.Query(`SELECT m.user_id,m.identity,COALESCE(r.up,0),COALESCE(r.down,0)
		FROM go_traffic_members m LEFT JOIN go_traffic_readings r
		ON r.node_id=m.node_id AND r.core=? AND r.user_id=m.user_id AND r.identity=m.identity
		WHERE m.node_id=?`, core, nodeID)
	if err != nil {
		return err
	}
	defer rows.Close()
	type reading struct {
		userID   int64
		identity []byte
		current  domain.TrafficCounter
		delta    domain.TrafficCounter
	}
	var changes []reading
	for rows.Next() {
		var r reading
		var previous domain.TrafficCounter
		if err := rows.Scan(&r.userID, &r.identity, &previous.UploadBytes, &previous.DownloadBytes); err != nil {
			return err
		}
		current, ok := counters[string(r.identity)]
		if !ok || current == previous {
			continue
		}
		r.current = current
		r.delta.UploadBytes = counterDelta(previous.UploadBytes, current.UploadBytes)
		r.delta.DownloadBytes = counterDelta(previous.DownloadBytes, current.DownloadBytes)
		changes = append(changes, r)
	}
	if err := rows.Err(); err != nil {
		return err
	}
	if err := rows.Close(); err != nil || len(changes) == 0 {
		return err
	}
	checkpoint, err := tx.Prepare(`INSERT INTO go_traffic_readings(node_id,core,user_id,identity,up,down) VALUES(?,?,?,?,?,?)
		ON CONFLICT(node_id,core,user_id) DO UPDATE SET identity=excluded.identity,up=excluded.up,down=excluded.down`)
	if err != nil {
		return err
	}
	defer checkpoint.Close()
	add, err := tx.Prepare(`UPDATE go_user_traffic SET up=up+MIN(?,9223372036854775807-up),
		down=down+MIN(?,9223372036854775807-down) WHERE user_id=?`)
	if err != nil {
		return err
	}
	defer add.Close()
	for _, r := range changes {
		if _, err := checkpoint.Exec(nodeID, core, r.userID, r.identity, r.current.UploadBytes, r.current.DownloadBytes); err != nil {
			return err
		}
		if _, err := add.Exec(r.delta.UploadBytes, r.delta.DownloadBytes, r.userID); err != nil {
			return err
		}
	}
	return nil
}
