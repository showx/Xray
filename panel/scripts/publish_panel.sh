#!/usr/bin/env bash
# Invoked on the systemd host by publish.sh.
set -euo pipefail
mode=$1 unit=$2 target=$3 health=$4 stage=$5 digest=$6
die() { echo "$*" >&2; exit 1; }
[[ $mode == publish || $mode == rollback ]] || die "未知操作"
[[ $unit =~ ^[a-zA-Z0-9][a-zA-Z0-9_.@:-]*$ ]] || die "无效的 systemd 服务名"

main_pid() { systemctl show "$unit" -p MainPID --value; }
pid=$(main_pid)
[[ $pid =~ ^[1-9][0-9]*$ ]] || die "服务未运行，无法核对当前面板程序"
if [[ -z $target ]]; then
  target=$(readlink -e "/proc/$pid/exe")
else
  [[ $target == /* ]] || die "--path 需要绝对路径"
  target=$(readlink -e -- "$target") || die "找不到指定的程序"
fi
[[ ${target##*/} == xray-panel ]] || die "服务主进程不是 xray-panel；请核对 --unit 和 --path"
[[ -f $target && -x $target ]] || die "目标不是可执行的普通文件"
dir=$(dirname "$target")
exec 9< "$dir"
flock -n 9 || die "此目录已有发布任务"
pid=$(main_pid)
if [[ ! $pid =~ ^[1-9][0-9]*$ || ! /proc/$pid/exe -ef $target ]]; then
  die "--path 与运行中服务的可执行文件不一致"
fi
[[ ! -L $target.previous ]] || die "备份路径不能是符号链接"
[[ ! -e $target.previous || -f $target.previous ]] || die "备份路径不是普通文件"

healthy() {
  local pid reply
  pid=$(main_pid) || return 1
  [[ $pid =~ ^[1-9][0-9]*$ && /proc/$pid/exe -ef $target ]] || return 1
  systemctl is-active --quiet "$unit" || return 1
  reply=$(curl -fsS --noproxy '*' --max-time 2 -- "$health" 2>/dev/null) || return 1
  [[ $reply =~ ^[[:space:]]*\{[[:space:]]*\"ok\"[[:space:]]*:[[:space:]]*true[[:space:]]*\}[[:space:]]*$ ]]
}
restart_and_check() {
  systemctl restart "$unit" || return 1
  local attempt
  for ((attempt=0; attempt<15; attempt++)); do
    if healthy; then return 0; fi
    sleep 1
  done
  return 1
}

tmp=$(mktemp -d "$dir/.xray-panel-publish.XXXXXXXX")
restore=0
finish() {
  local status=$?
  trap - EXIT HUP INT TERM
  if (( restore )); then
    echo "发布未通过，正在恢复原版本" >&2
    if [[ ! $tmp/before -ef $target ]] && ! mv -fT -- "$tmp/before" "$target"; then
      echo "无法恢复 $target；原程序保存在 $tmp/before。已保留暂存目录 $tmp" >&2
      exit 1
    fi
    if [[ -f $tmp/old-backup ]]; then
      if [[ ! $tmp/old-backup -ef $target.previous ]]; then
        mv -fT -- "$tmp/old-backup" "$target.previous" || die "旧备份保存在 $tmp/old-backup"
      fi
    else
      rm -f -- "$target.previous"
    fi
    if restart_and_check; then
      echo "原版本已恢复"
    else
      echo "已恢复原程序 $target，健康检查失败，请检查 $unit 的日志" >&2
    fi
    status=1
  fi
  rm -f -- "$tmp/new" "$tmp/before" "$tmp/backup" "$tmp/old-backup"
  rmdir -- "$tmp"
  exit "$status"
}
trap finish EXIT
trap 'exit 1' HUP INT TERM

if [[ $mode == publish ]]; then
  [[ $stage =~ ^/tmp/xray-panel-publish\.[a-zA-Z0-9]+$ && $digest =~ ^[0-9a-f]{64}$ ]] || die "无效的暂存文件或校验值"
  # Preserve the installed file's ownership, permissions and security context.
  cp --preserve=all -- "$target" "$tmp/new"
  cat -- "$stage/new" > "$tmp/new"
  actual=$(sha256sum "$tmp/new")
  [[ ${actual%% *} == "$digest" ]] || die "上传的文件校验失败"
  if cmp -s -- "$target" "$tmp/new" && healthy; then
    echo "服务已运行相同版本"
    exit 0
  fi
else
  [[ -f $target.previous && -x $target.previous ]] || die "没有可回退的版本 $target.previous"
  cp --preserve=all -- "$target.previous" "$tmp/new"
fi

# Stage everything on the destination filesystem so each rename is atomic.
ln -- "$target" "$tmp/before"
ln -- "$target" "$tmp/backup"
if [[ -f $target.previous ]]; then ln -- "$target.previous" "$tmp/old-backup"; fi
restore=1
if [[ ! $tmp/backup -ef $target.previous ]]; then mv -fT -- "$tmp/backup" "$target.previous"; fi
mv -fT -- "$tmp/new" "$target"
restart_and_check || die "服务未通过健康检查"
restore=0
echo "$unit 已通过健康检查，上一个版本保存在 $target.previous"
