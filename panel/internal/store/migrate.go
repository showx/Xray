package store

import (
	"database/sql"
	"encoding/json"
	"errors"
	"fmt"
	"strconv"
)

func hasLegacyNodes(tx *sql.Tx) (bool, error) {
	var ok bool
	err := tx.QueryRow("SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='nodes')").Scan(&ok)
	return ok, err
}

func (s *Store) migrate(tx *sql.Tx) error {
	users, err := tx.Query("SELECT id FROM users ORDER BY id")
	if err != nil {
		return err
	}
	var ids []int64
	for users.Next() {
		var id int64
		if err = users.Scan(&id); err != nil {
			users.Close()
			return err
		}
		ids = append(ids, id)
	}
	if err = users.Err(); err != nil {
		users.Close()
		return err
	}
	users.Close()
	for _, id := range ids {
		if err = s.createCredentials(tx, id); err != nil {
			return err
		}
	}
	exists, err := hasLegacyNodes(tx)
	if err != nil || !exists {
		return err
	}
	rows, err := tx.Query("SELECT * FROM nodes ORDER BY status='new',id")
	if err != nil {
		return err
	}
	defer rows.Close()
	cols, err := rows.Columns()
	if err != nil {
		return err
	}
	var imported []Node
	for rows.Next() {
		vals := make([]sql.NullString, len(cols))
		dest := make([]any, len(cols))
		for i := range vals {
			dest[i] = &vals[i]
		}
		if err = rows.Scan(dest...); err != nil {
			return err
		}
		m := make(map[string]string, len(cols))
		for i, k := range cols {
			m[k] = vals[i].String
		}
		n, err := s.legacyNode(m)
		if err != nil {
			return err
		}
		imported = append(imported, n)
	}
	if err = rows.Err(); err != nil {
		return err
	}
	rows.Close()
	for _, n := range imported {
		data, err := s.pack(n)
		if err != nil {
			return err
		}
		status := "new"
		target := ""
		mode := ""
		if n.Status != "new" {
			status = "migration"
			target = data
			mode = "sync"
		}
		if _, err = tx.Exec("INSERT INTO go_nodes(id,draft,target,mode,status) VALUES(?,?,?,?,?)", n.ID, data, target, mode, status); err != nil {
			return err
		}
		if err = registerTarget(tx, n); errors.Is(err, ErrConflict) {
			// A second legacy row for this host is an editable local draft. Only the
			// canonical row can send SSH commands to that same machine.
			_, err = tx.Exec("UPDATE go_nodes SET target='',mode='',status='duplicate',last_error=? WHERE id=?", err.Error(), n.ID)
		}
		if err != nil {
			return err
		}
	}
	return nil
}

func (s *Store) legacyNode(m map[string]string) (Node, error) {
	num := func(key string, fallback int) int {
		v, err := strconv.Atoi(m[key])
		if err != nil {
			return fallback
		}
		return v
	}
	n := Node{
		ID:                int64(num("id", 0)),
		Name:              m["name"],
		Host:              m["host"],
		SSHUser:           m["ssh_user"],
		AuthType:          m["auth_type"],
		SSHPort:           num("ssh_port", 22),
		PublicPort:        num("public_port", 443),
		PortTrojanReality: num("port_trojan_reality", 8443),
		PortTrojanTLS:     num("port_trojan_tls", 9443),
		PortHysteria2:     num("port_hysteria2", 5678),
		PortVLESSWSTLS:    num("port_vless_ws_tls", 2083),
		PortVLESSGRPCTLS:  num("port_vless_grpc_tls", 2053),
		SNI:               m["sni"],
		Dest:              m["dest"],
		ShortID:           m["short_id"],
		PrivateKey:        m["private_key"],
		PublicKey:         m["public_key"],
		TLSDomain:         m["tls_domain"],
		TLSCertMode:       m["tls_cert_mode"],
		TLSCertPath:       m["tls_cert_path"],
		TLSKeyPath:        m["tls_key_path"],
		WSPath:            m["ws_path"],
		GRPCServiceName:   m["grpc_service_name"],
		Status:            m["status"],
		Enabled:           num("enabled", 1) != 0,
	}
	if raw := m["protocols_json"]; raw != "" {
		if err := json.Unmarshal([]byte(raw), &n.Protocols); err != nil {
			return Node{}, err
		}
	}
	if len(n.Protocols) == 0 {
		n.Protocols = []string{"vless_reality"}
	}
	for k, p := range map[string]*string{"ssh_secret_enc": &n.SSHSecret, "tls_cert_pem_enc": &n.TLSCertPEM, "tls_key_pem_enc": &n.TLSKeyPEM} {
		if raw := m[k]; raw != "" {
			b, err := s.unseal(raw)
			if err != nil {
				return Node{}, fmt.Errorf("导入节点 %d 的 %s: %w", n.ID, k, err)
			}
			*p = string(b)
		}
	}
	return n, nil
}
