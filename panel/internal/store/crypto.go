package store

import (
	"bytes"
	"crypto/aes"
	"crypto/cipher"
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha256"
	"encoding/base64"
	"encoding/binary"
	"errors"
	"io"
	"os"
	"path/filepath"
	"strings"
	"time"
)

func randomBytes(n int) ([]byte, error) {
	b := make([]byte, n)
	_, err := io.ReadFull(rand.Reader, b)
	return b, err
}

func token() (string, error) {
	b, err := randomBytes(32)
	return base64.RawURLEncoding.EncodeToString(b), err
}

func digest(s string) []byte {
	h := sha256.Sum256([]byte(s))
	return h[:]
}

func loadKey(dir string, allowNew bool) ([]byte, error) {
	path := filepath.Join(dir, "secret.key")
	raw, err := os.ReadFile(path)
	if errors.Is(err, os.ErrNotExist) && allowNew {
		key, err := randomBytes(32)
		if err != nil {
			return nil, err
		}
		f, err := os.OpenFile(path, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
		if err != nil {
			return nil, err
		}
		_, err = f.WriteString(base64.URLEncoding.EncodeToString(key))
		if err == nil {
			err = f.Sync()
		}
		closeErr := f.Close()
		if err != nil {
			return nil, err
		}
		return key, closeErr
	}
	if err != nil {
		return nil, err
	}
	key, err := base64.URLEncoding.DecodeString(strings.TrimSpace(string(raw)))
	if err != nil || len(key) != 32 {
		return nil, errors.New("data/secret.key 无效")
	}
	return key, nil
}

// Fernet v0x80 frames are also readable by the original Python panel.
func (s *Store) seal(plain []byte) (string, error) {
	block, err := aes.NewCipher(s.key[16:])
	if err != nil {
		return "", err
	}
	padding := aes.BlockSize - len(plain)%aes.BlockSize
	padded := append(bytes.Clone(plain), bytes.Repeat([]byte{byte(padding)}, padding)...)
	frame := make([]byte, 25+len(padded))
	frame[0] = 0x80
	binary.BigEndian.PutUint64(frame[1:9], uint64(time.Now().Unix()))
	if _, err = io.ReadFull(rand.Reader, frame[9:25]); err != nil {
		return "", err
	}
	cipher.NewCBCEncrypter(block, frame[9:25]).CryptBlocks(frame[25:], padded)
	mac := hmac.New(sha256.New, s.key[:16])
	mac.Write(frame)
	return base64.URLEncoding.EncodeToString(mac.Sum(frame)), nil
}

func (s *Store) unseal(token string) ([]byte, error) {
	frame, err := base64.URLEncoding.DecodeString(token)
	bad := errors.New("密钥与加密数据不匹配或数据已损坏")
	if err != nil || len(frame) < 73 || frame[0] != 0x80 || (len(frame)-57)%16 != 0 {
		return nil, bad
	}
	end := len(frame) - 32
	mac := hmac.New(sha256.New, s.key[:16])
	mac.Write(frame[:end])
	if !hmac.Equal(mac.Sum(nil), frame[end:]) {
		return nil, bad
	}
	block, err := aes.NewCipher(s.key[16:])
	if err != nil {
		return nil, err
	}
	body := frame[25:end]
	cipher.NewCBCDecrypter(block, frame[9:25]).CryptBlocks(body, body)
	n := int(body[len(body)-1])
	if n < 1 || n > 16 || !bytes.Equal(body[len(body)-n:], bytes.Repeat([]byte{byte(n)}, n)) {
		return nil, bad
	}
	return body[:len(body)-n], nil
}
