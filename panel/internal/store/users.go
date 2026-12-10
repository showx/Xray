package store

import (
	"database/sql"
	"fmt"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/google/uuid"
	"xraypanel/internal/domain"
)

func uuid4() (string, error) {
	id, err := uuid.NewRandom()
	return id.String(), err
}

func validUUID(v string) bool {
	id, err := uuid.Parse(v)
	return err == nil && id != uuid.Nil && id.String() == v
}

func (s *Store) createCredentials(tx *sql.Tx, id int64) error {
	t, err := token()
	if err != nil {
		return err
	}
	hy, err := token()
	if err != nil {
		return err
	}
	et, err := s.seal([]byte(t))
	if err != nil {
		return err
	}
	eh, err := s.seal([]byte(hy))
	if err != nil {
		return err
	}
	_, err = tx.Exec("INSERT INTO go_credentials(user_id,lookup,token_enc,hy_enc) VALUES(?,?,?,?)", id, digest(t), et, eh)
	return err
}

type queryer interface {
	Query(string, ...any) (*sql.Rows, error)
}

func (s *Store) readUsers(q queryer, where string, args ...any) ([]User, error) {
	rows, err := q.Query(`SELECT id,name,uuid,remark,enabled,token_enc,hy_enc,t.up,t.down,t.sampled_at
		FROM users JOIN go_credentials c ON c.user_id=id LEFT JOIN go_user_traffic t ON t.user_id=id `+where+" ORDER BY id", args...)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var result []User
	for rows.Next() {
		var u User
		var et, eh string
		var up, down, sampled sql.NullInt64
		if err = rows.Scan(&u.ID, &u.Name, &u.UUID, &u.Remark, &u.Enabled, &et, &eh, &up, &down, &sampled); err != nil {
			return nil, err
		}
		if sampled.Valid {
			u.Traffic = &domain.UserTraffic{TrafficCounter: domain.TrafficCounter{UploadBytes: up.Int64, DownloadBytes: down.Int64}, SampledAt: sampled.Int64}
		}
		b, err := s.unseal(et)
		if err != nil {
			return nil, err
		}
		u.Token = string(b)
		b, err = s.unseal(eh)
		if err != nil {
			return nil, err
		}
		u.HYPassword = string(b)
		result = append(result, u)
	}
	return result, rows.Err()
}
func (s *Store) Users() ([]User, error) { return s.readUsers(s.db, "") }

func (s *Store) User(id int64) (User, error) {
	users, err := s.readUsers(s.db, "WHERE id=?", id)
	if err != nil {
		return User{}, err
	}
	if len(users) == 0 {
		return User{}, sql.ErrNoRows
	}
	return users[0], nil
}

func validateUserName(name string) error {
	if name == "" || utf8.RuneCountInString(name) > 128 {
		return fmt.Errorf("%w：账号名应为 1–128 字符", ErrInvalid)
	}
	return nil
}

func (s *Store) insertUser(tx *sql.Tx, u User) (int64, error) {
	u.UUID = strings.ToLower(strings.TrimSpace(u.UUID))
	if u.UUID == "" {
		id, err := uuid4()
		if err != nil {
			return 0, err
		}
		u.UUID = id
	} else {
		if !validUUID(u.UUID) {
			return 0, fmt.Errorf("%w：请输入标准 UUID", ErrInvalid)
		}
		var exists bool
		if err := tx.QueryRow("SELECT EXISTS(SELECT 1 FROM users WHERE lower(uuid)=?)", u.UUID).Scan(&exists); err != nil {
			return 0, err
		}
		if exists {
			return 0, fmt.Errorf("%w：该 UUID 已使用", ErrConflict)
		}
	}
	res, err := tx.Exec("INSERT INTO users(name,uuid,enabled,remark,created_at) VALUES(?,?,?,?,?)", u.Name, u.UUID, u.Enabled, u.Remark, time.Now().UTC().Format(time.RFC3339))
	if err != nil {
		return 0, err
	}
	id, err := res.LastInsertId()
	if err != nil {
		return 0, err
	}
	return id, s.createCredentials(tx, id)
}

func (s *Store) SaveUser(u User) (int64, error) {
	u.Name = strings.TrimSpace(u.Name)
	if err := validateUserName(u.Name); err != nil {
		return 0, err
	}
	err := s.transaction(func(tx *sql.Tx) error {
		if u.ID == 0 {
			var err error
			u.ID, err = s.insertUser(tx, u)
			if err != nil {
				return err
			}
		} else {
			var oldName string
			var oldEnabled bool
			if err := tx.QueryRow("SELECT name,enabled FROM users WHERE id=?", u.ID).Scan(&oldName, &oldEnabled); err != nil {
				return err
			}
			if err := affected(tx.Exec("UPDATE users SET name=?,remark=?,enabled=? WHERE id=?", u.Name, u.Remark, u.Enabled, u.ID)); err != nil {
				return err
			}
			if oldName == u.Name && oldEnabled == u.Enabled {
				return nil
			}
		}
		return syncAccounts(tx)
	})
	return u.ID, err
}

func (s *Store) CreateUsers(names []string, remark string, enabled bool) ([]int64, error) {
	if len(names) == 0 || len(names) > 100 {
		return nil, fmt.Errorf("%w：每批请填写 1–100 个账号名", ErrInvalid)
	}
	remark = strings.TrimSpace(remark)
	if utf8.RuneCountInString(remark) > 1024 {
		return nil, fmt.Errorf("%w：备注最多 1024 个字符", ErrInvalid)
	}
	ids := make([]int64, 0, len(names))
	err := s.transaction(func(tx *sql.Tx) error {
		for i, raw := range names {
			name := strings.TrimSpace(raw)
			if err := validateUserName(name); err != nil {
				return fmt.Errorf("第 %d 个账号：%w", i+1, err)
			}
			// Checking inside the transaction also catches duplicates in this request.
			var exists bool
			if err := tx.QueryRow("SELECT EXISTS(SELECT 1 FROM users WHERE name=?)", name).Scan(&exists); err != nil {
				return err
			}
			if exists {
				return fmt.Errorf("%w：账号名「%s」已存在或重复", ErrConflict, name)
			}
			id, err := s.insertUser(tx, User{Name: name, Remark: remark, Enabled: enabled})
			if err != nil {
				return err
			}
			ids = append(ids, id)
		}
		return syncAccounts(tx)
	})
	if err != nil {
		return nil, err
	}
	return ids, nil
}

func (s *Store) SetUserEnabled(id int64, enabled bool) error {
	return s.transaction(func(tx *sql.Tx) error {
		var current bool
		if err := tx.QueryRow("SELECT enabled FROM users WHERE id=?", id).Scan(&current); err != nil {
			return err
		}
		if current == enabled {
			return nil
		}
		if err := affected(tx.Exec("UPDATE users SET enabled=? WHERE id=?", enabled, id)); err != nil {
			return err
		}
		return syncAccounts(tx)
	})
}

func (s *Store) DeleteUser(id int64) error {
	return s.transaction(func(tx *sql.Tx) error {
		if err := affected(tx.Exec("DELETE FROM users WHERE id=?", id)); err != nil {
			return err
		}
		return syncAccounts(tx)
	})
}
func (s *Store) RotateToken(id int64) error {
	t, err := token()
	if err != nil {
		return err
	}
	enc, err := s.seal([]byte(t))
	if err != nil {
		return err
	}
	return affected(s.db.Exec("UPDATE go_credentials SET lookup=?,token_enc=? WHERE user_id=?", digest(t), enc, id))
}
func (s *Store) RotateCredentials(id int64) error {
	uuid, err := uuid4()
	if err != nil {
		return err
	}
	hy, err := token()
	if err != nil {
		return err
	}
	enc, err := s.seal([]byte(hy))
	if err != nil {
		return err
	}
	return s.transaction(func(tx *sql.Tx) error {
		if err := affected(tx.Exec("UPDATE users SET uuid=? WHERE id=?", uuid, id)); err != nil {
			return err
		}
		if err := affected(tx.Exec("UPDATE go_credentials SET hy_enc=? WHERE user_id=?", enc, id)); err != nil {
			return err
		}
		return syncAccounts(tx)
	})
}

func (s *Store) Subscription(t string) (User, []Node, error) {
	if len(t) != 43 {
		return User{}, nil, sql.ErrNoRows
	}
	var u User
	var nodes []Node
	err := s.transaction(func(tx *sql.Tx) error {
		users, err := s.readUsers(tx, "WHERE lookup=? AND enabled=1", digest(t))
		if err != nil {
			return err
		}
		if len(users) != 1 {
			return sql.ErrNoRows
		}
		u = users[0]
		const publishedNodes = `SELECT n.id, n.applied, n.draft, n.desired_version,
				n.applied_version, n.status, n.last_error
			FROM go_nodes n JOIN go_members m ON m.node_id = n.id
			WHERE m.user_id = ? AND m.credential = ? AND n.applied <> '' AND n.mode <> 'retire'
			ORDER BY n.id`
		rows, err := tx.Query(publishedNodes, u.ID, credential(u))
		if err != nil {
			return err
		}
		defer rows.Close()
		for rows.Next() {
			var n Node
			var enc, draft string
			if err = rows.Scan(&n.ID, &enc, &draft, &n.DesiredVersion, &n.AppliedVersion, &n.Status, &n.LastError); err != nil {
				return err
			}
			d, err := s.unpack(draft)
			if err != nil {
				return err
			}
			if d.Enabled {
				v, err := s.unpack(enc)
				if err != nil {
					return err
				}
				v.ID = n.ID
				v.DesiredVersion = n.DesiredVersion
				v.AppliedVersion = n.AppliedVersion
				v.Status = n.Status
				nodes = append(nodes, v)
			}
		}
		return rows.Err()
	})
	if err != nil {
		return User{}, nil, err
	}
	return u, nodes, nil
}

func credential(u User) []byte { return digest(u.UUID + "\x00" + u.HYPassword) }
