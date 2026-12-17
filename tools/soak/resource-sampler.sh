#!/usr/bin/env bash
# Samples system and per-process resources for long-running tests and appends them to a CSV file on persistent
# storage, one line per interval, flushed as it goes (a crash or restart loses at most one interval).
#
#   tools/soak/resource-sampler.sh <out.csv> <interval-seconds> <pid> [<pid>...]
#
# Columns: time, system CPU %, RAM used and available (MiB), swap used (MiB), GPU utilization %, VRAM used and total
# (MiB), then per watched process: CPU %, resident MiB, GPU memory MiB. GPU columns come from nvidia-smi, or from
# /sys/class/drm (amdgpu) when nvidia-smi is not present; they stay empty when neither is available.
# Optional safety stop: LINUXSPLIT_SOAK_MIN_FREE_VRAM_MIB=<n> stops the watched processes (SIGTERM) when free video
# memory falls below n MiB, and records why. The sampler ends when the first watched process (the one under test)
# has ended.
set -u
out=${1:?output csv}; interval=${2:?interval seconds}; shift 2
pids=("$@"); [ ${#pids[@]} -gt 0 ] || { echo "no pid given" >&2; exit 2; }
min_free=${LINUXSPLIT_SOAK_MIN_FREE_VRAM_MIB:-}
mkdir -p "$(dirname "$out")"
ticks=$(getconf CLK_TCK)

cpu_total() { awk '/^cpu /{print $2+$3+$4+$5+$6+$7+$8+$9, $5+$6}' /proc/stat; }
proc_ticks() { awk '{print $14+$15}' "/proc/$1/stat" 2>/dev/null || echo 0; }
mem() { awk '/^MemTotal/{t=$2}/^MemAvailable/{a=$2}/^SwapTotal/{st=$2}/^SwapFree/{sf=$2}
             END{printf "%d,%d,%d", (t-a)/1024, a/1024, (st-sf)/1024}' /proc/meminfo; }
gpu() {
  if command -v nvidia-smi >/dev/null; then
    nvidia-smi --query-gpu=utilization.gpu,memory.used,memory.total --format=csv,noheader,nounits 2>/dev/null \
      | head -1 | tr -d ' '
  else
    local d; d=$(ls -d /sys/class/drm/card*/device 2>/dev/null | head -1)
    if [ -n "$d" ] && [ -r "$d/mem_info_vram_used" ]; then
      echo "$(cat "$d/gpu_busy_percent"),$(( $(cat "$d/mem_info_vram_used") / 1048576 )),$(( $(cat "$d/mem_info_vram_total") / 1048576 ))"
    else echo ",,"; fi
  fi
}
proc_vram() {  # per-process GPU memory from the nvidia-smi process table (graphics and compute)
  command -v nvidia-smi >/dev/null || { echo ""; return; }
  nvidia-smi 2>/dev/null | awk -v p="$1" '$1=="|" && $5==p {v=$(NF-1); sub("MiB","",v); s+=v} END{print s+0}'
}

header="time,cpu_pct,ram_used_mib,ram_avail_mib,swap_used_mib,gpu_util_pct,vram_used_mib,vram_total_mib"
for p in "${pids[@]}"; do header+=",p${p}_cpu_pct,p${p}_rss_mib,p${p}_vram_mib"; done
[ -s "$out" ] || echo "$header" >> "$out"

read -r prev_all prev_idle < <(cpu_total)
declare -A prev_p; for p in "${pids[@]}"; do prev_p[$p]=$(proc_ticks "$p"); done
while :; do
  sleep "$interval"
  read -r all idle < <(cpu_total)
  d_all=$((all - prev_all)); d_idle=$((idle - prev_idle)); prev_all=$all; prev_idle=$idle
  cpu=$(awk -v a="$d_all" -v i="$d_idle" 'BEGIN{printf "%.1f", (a>0 ? 100*(a-i)/a : 0)}')
  g=$(gpu)
  line="$(date -Iseconds),$cpu,$(mem),$g"
  for p in "${pids[@]}"; do
    if [ -d "/proc/$p" ]; then
      t=$(proc_ticks "$p"); dt=$((t - ${prev_p[$p]})); prev_p[$p]=$t
      pc=$(awk -v d="$dt" -v k="$ticks" -v s="$interval" 'BEGIN{printf "%.1f", 100*d/k/s}')
      rss=$(awk '/^VmRSS/{printf "%d", $2/1024}' "/proc/$p/status" 2>/dev/null)
      line+=",$pc,$rss,$(proc_vram "$p")"
    else line+=",,,"; fi
  done
  echo "$line" >> "$out"
  [ -d "/proc/${pids[0]}" ] || break
  if [ -n "$min_free" ]; then
    used=$(echo "$g" | cut -d, -f2); total=$(echo "$g" | cut -d, -f3)
    if [ -n "$used" ] && [ -n "$total" ] && [ $((total - used)) -lt "$min_free" ]; then
      echo "# $(date -Iseconds) stopped: free video memory $((total - used)) MiB below $min_free MiB" >> "$out"
      kill -TERM "${pids[@]}" 2>/dev/null
      break
    fi
  fi
done
