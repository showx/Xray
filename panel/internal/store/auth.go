package store

import (
	"database/sql"
	"errors"
	"fmt"
	"strings"
	"time"

	"golang.org/x/crypto/bcrypt"
)

var ErrConflict = errors.New("操作冲突")
var ErrInvalid = errors.New("参数无效")

func (s *Store) AdminExists() (bool, error) {
	var exists bool
	err := s.db.QueryRow("SELECT EXISTS(SELECT 1 FROM admin WHERE id=1)").Scan(&exists)
	return exists, err
}

func (s *Store) CreateAdmin(username, password string) error {
	username = strings.TrimSpace(username)
	if len(username) < 2 || len(username) > 128 || len(password) < 12 || len(password) > 72 {
		return fmt.Errorf("%w：管理员名 2–128 字节，密码 12–72 字节", ErrInvalid)
	}
	hash, err := bcrypt.GenerateFromPassword([]byte(password), bcrypt.DefaultCost)
	if err != nil {
		return err
	}
	result, err := s.db.Exec("INSERT OR IGNORE INTO admin(id,username,password_hash) VALUES(1,?,?)", username, string(hash))
	if err = affected(result, err); errors.Is(err, sql.ErrNoRows) {
		return fmt.Errorf("%w：管理员已存在", ErrConflict)
	}
	return err
}

func (s *Store) Authenticate(username, password string) bool {
	var hash, admin string
	if err := s.db.QueryRow("SELECT username,password_hash FROM admin WHERE id=1").Scan(&admin, &hash); err != nil {
		return false
	}
	ok := bcrypt.CompareHashAndPassword([]byte(hash), []byte(password)) == nil
	return ok && strings.TrimSpace(username) == admin
}

func (s *Store) NewSession(username string) (string, error) {
	t, err := token()
	if err != nil {
		return "", err
	}
	now := time.Now()
	err = s.transaction(func(tx *sql.Tx) error {
		if _, err := tx.Exec("DELETE FROM go_sessions WHERE expires<=?", now.Unix()); err != nil {
			return err
		}
		return affected(tx.Exec("INSERT INTO go_sessions(hash,username,expires) SELECT ?,username,? FROM admin WHERE username=?", digest(t), now.Add(8*time.Hour).Unix(), username))
	})
	return t, err
}
func (s *Store) Session(t string) (string, error) {
	var user string
	err := s.db.QueryRow("SELECT username FROM go_sessions WHERE hash=? AND expires>?", digest(t), time.Now().Unix()).Scan(&user)
	return user, err
}
func (s *Store) Logout(t string) error {
	_, err := s.db.Exec("DELETE FROM go_sessions WHERE hash=?", digest(t))
	return err
}
