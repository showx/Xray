package store

import (
	"database/sql"
	"encoding/json"
	"fmt"
	"net"
	"strconv"
	"strings"
)

func (s *Store) pack(n Node) (string, error) {
	b, err := json.Marshal(n)
	if err != nil {
		return "", err
	}
	return s.seal(b)
}
func (s *Store) unpack(v string) (Node, error) {
	var n Node
	b, err := s.unseal(v)
	if err != nil {
		return n, err
	}
	err = json.Unmarshal(b, &n)
	return n, err
}

const draftCols = "id,draft,desired_version,applied_version,status,last_error"

type scanner interface{ Scan(...any) error }

func (s *Store) readNode(row scanner) (Node, error) {
	var enc, status, msg string
	var id, dv, av int64
	err := row.Scan(&id, &enc, &dv, &av, &status, &msg)
	if err != nil {
		return Node{}, err
	}
	n, err := s.unpack(enc)
	n.ID = id
	n.Status = status
	n.LastError = msg
	n.DesiredVersion = dv
	n.AppliedVersion = av
	return n, err
}
func (s *Store) Nodes() ([]Node, error) {
	rows, err := s.db.Query("SELECT " + draftCols + " FROM go_nodes ORDER BY id")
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
		nodes = append(nodes, n)
	}
	return nodes, rows.Err()
}
func (s *Store) Node(id int64) (Node, error) {
	return s.readNode(s.db.QueryRow("SELECT "+draftCols+" FROM go_nodes WHERE id=?", id))
}

func endpoint(n Node) string {
	h := strings.TrimSuffix(strings.ToLower(strings.TrimSpace(n.Host)), ".")
	if ip := net.ParseIP(strings.Trim(h, "[]")); ip != nil {
		h = ip.String()
	}
	return net.JoinHostPort(h, strconv.Itoa(n.SSHPort))
}

func registerTarget(tx *sql.Tx, n Node) error {
	host, fp := endpoint(n), strings.TrimSpace(n.SSHFingerprint)
	var other int64
	err := tx.QueryRow("SELECT node_id FROM go_targets WHERE node_id<>? AND (endpoint=? OR fingerprint=NULLIF(?,'')) LIMIT 1", n.ID, host, fp).Scan(&other)
	if err == nil {
		return fmt.Errorf("%w：SSH 地址或主机指纹已登记于节点 #%d", ErrConflict, other)
	}
	if err != sql.ErrNoRows {
		return err
	}
	_, err = tx.Exec("INSERT INTO go_targets(node_id,endpoint,fingerprint) VALUES(?,?,NULLIF(?,'')) ON CONFLICT(node_id) DO UPDATE SET endpoint=excluded.endpoint,fingerprint=excluded.fingerprint", n.ID, host, fp)
	return err
}

func (s *Store) SaveNode(n Node) (int64, error) {
	err := s.transaction(func(tx *sql.Tx) error {
		if n.ID == 0 {
			enc, err := s.pack(n)
			if err != nil {
				return err
			}
			res, err := tx.Exec("INSERT INTO go_nodes(draft) VALUES(?)", enc)
			if err != nil {
				return err
			}
			n.ID, err = res.LastInsertId()
			if err != nil {
				return err
			}
			return registerTarget(tx, n)
		}
		var draft, target string
		if err := tx.QueryRow("SELECT draft,target FROM go_nodes WHERE id=?", n.ID).Scan(&draft, &target); err != nil {
			return err
		}
		old, err := s.unpack(draft)
		if err != nil {
			return err
		}
		if target != "" && endpoint(old) != endpoint(n) {
			return fmt.Errorf("%w：请先退役原节点，再更换 SSH 地址或端口", ErrConflict)
		}
		if n.SSHSecret == "" {
			n.SSHSecret = old.SSHSecret
		}
		if n.TLSCertPEM == "" {
			n.TLSCertPEM = old.TLSCertPEM
		}
		if n.TLSKeyPEM == "" {
			n.TLSKeyPEM = old.TLSKeyPEM
		}
		n.PrivateKey = old.PrivateKey
		n.PublicKey = old.PublicKey
		n.ShortID = old.ShortID
		enc, err := s.pack(n)
		if err != nil {
			return err
		}
		if err = registerTarget(tx, n); err != nil {
			return err
		}
		_, err = tx.Exec("UPDATE go_nodes SET draft=?,status=CASE WHEN status='duplicate' THEN 'new' ELSE status END WHERE id=?", enc, n.ID)
		return err
	})
	return n.ID, err
}

func (s *Store) DeleteNode(id int64) error {
	return s.transaction(func(tx *sql.Tx) error {
		var managed, busy bool
		if err := tx.QueryRow("SELECT target<>'' OR applied<>'',EXISTS(SELECT 1 FROM go_jobs WHERE node_id=? AND status IN ('queued','running')) FROM go_nodes WHERE id=?", id, id).Scan(&managed, &busy); err != nil {
			return err
		}
		if managed || busy {
			return fmt.Errorf("%w：先完成退役和待处理任务，再删除节点", ErrConflict)
		}
		return affected(tx.Exec("DELETE FROM go_nodes WHERE id=?", id))
	})
}
