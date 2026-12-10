#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"

usage() {
  cat <<'EOF'
bash panel/publish.sh --build-only [--arch amd64|arm64]
bash panel/publish.sh --host SSH_HOST [--unit xray-panel.service] [--path /opt/xray-panel/xray-panel] [--arch amd64|arm64] [--health-url URL]
bash panel/publish.sh --rollback --host SSH_HOST [--unit UNIT] [--path BINARY] [--health-url URL]
EOF
}
die() { echo "$*" >&2; exit 1; }

mode=publish
host='' arch='' target=''
unit=xray-panel.service
health=http://127.0.0.1:8080/healthz
while (($#)); do
  case $1 in
    --build-only|--rollback)
      [[ $mode == publish ]] || die "只能选择一种发布模式"
      mode=${1#--}; shift ;;
    --host|--unit|--path|--arch|--health-url)
      [[ -n ${2:-} && $2 != --* ]] || die "$1 缺少参数"
      case $1 in
        --host) host=$2 ;; --unit) unit=$2 ;; --path) target=$2 ;;
        --arch) arch=$2 ;; --health-url) health=$2 ;;
      esac
      shift 2 ;;
    -h|--help) usage; exit ;;
    *) usage >&2; die "未知参数 $1" ;;
  esac
done

# Git Bash may run Windows OpenSSH. Keep remote POSIX paths as typed.
remote() { MSYS2_ARG_CONV_EXCL='*' ssh -T -o BatchMode=yes "$host" "$@"; }
stage='' snapshot=''
cleanup() {
  if [[ -n $snapshot ]]; then
    rm -f -- "$snapshot/xray-panel"
    rmdir -- "$snapshot"
  fi
  if [[ -n $stage ]]; then remote "rm -f -- $stage/new && rmdir -- $stage" || true; fi
}
trap cleanup EXIT
trap 'exit 1' HUP INT TERM
if [[ $mode != build-only ]]; then
  [[ $host =~ ^[a-zA-Z0-9_][a-zA-Z0-9_.@:-]*$ ]] || die "请用 --host 指定 SSH 主机或别名"
fi
if [[ $mode != rollback ]]; then
  if [[ -z $arch ]]; then
    if [[ $mode == build-only ]]; then
      arch=amd64
    else
      machine=$(remote uname -m)
      case $machine in
        x86_64) arch=amd64 ;; aarch64|arm64) arch=arm64 ;;
        *) die "不支持的服务器架构：$machine" ;;
      esac
    fi
  fi
  [[ $arch == amd64 || $arch == arm64 ]] || die "支持的 Linux 架构为 amd64 和 arm64"
  binary="bin/linux-$arch/xray-panel"
  if [[ $mode == build-only ]]; then
    GOOS=linux GOARCH="$arch" bash build.sh "$binary"
  else
    snapshot=$(mktemp -d)
    GOOS=linux GOARCH="$arch" bash build.sh "$binary" "$snapshot/xray-panel"
  fi
  echo "已构建 $(pwd)/$binary"
  [[ $mode != build-only ]] || exit 0
fi

digest=''
if [[ $mode == publish ]]; then
  binary="$snapshot/xray-panel"
  digest=$(sha256sum "$binary")
  digest=${digest%% *}
  remote_dir=$(remote 'mktemp -d /tmp/xray-panel-publish.XXXXXXXX')
  [[ $remote_dir =~ ^/tmp/xray-panel-publish\.[a-zA-Z0-9]+$ ]] || die "未获取到服务器暂存目录"
  stage=$remote_dir
  remote "cat > $stage/new" < "$binary"
fi

# ssh concatenates its arguments into a shell command. Quote each argument for
# the remote login shell, including empty values.
quote() { printf "'%s'" "${1//\'/\'\\\'\'}"; }
args=''
for arg in "$mode" "$unit" "$target" "$health" "$stage" "$digest"; do
  args+=" $(quote "$arg")"
done
remote "if [ \"\$(id -u)\" = 0 ]; then exec bash -s --$args; else exec sudo -n bash -s --$args; fi" < scripts/publish_panel.sh
