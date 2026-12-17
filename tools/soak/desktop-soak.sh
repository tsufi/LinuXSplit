#!/usr/bin/env bash
# Runs the desktop soak (`--benchmark <seconds> <json> soak`) in a nested virtual KWin session, never on the user's
# desktop, with resource samples written to persistent storage.
#
#   tools/soak/desktop-soak.sh <linuxsplit-binary> <seconds> [<out-dir>] [--gpu]
#
# Default: CPU-only rendering. KWin composites with QPainter, Xwayland runs without glamor and OpenGL goes to Mesa's
# software rasterizer, so the session uses no video memory. That keeps a long soak from competing with games or OBS
# for the GPU (a GPU-backed 24-hour soak was once interrupted by a machine-wide video memory shortage).
#
# --gpu renders on the real GPU, as the 2026-12-16 soaks did. Long GPU-backed runs need the owner's approval first;
# the script refuses unless LINUXSPLIT_SOAK_GPU_APPROVED=yes is set. In GPU mode the soak stops by itself when free
# video memory falls below LINUXSPLIT_SOAK_MIN_FREE_VRAM_MIB (default 1024).
#
# Output (default verification/soak-<time>/, git-ignored): result.json, app.log, kwin.log, resources.csv (one
# line every 10 s: system CPU, RAM, swap, GPU utilization, VRAM, and CPU/RSS/VRAM of the app, KWin and Xwayland).
set -eu
gpu=no; args=()
for a in "$@"; do if [ "$a" = --gpu ]; then gpu=yes; else args+=("$a"); fi; done
bin=$(realpath "${args[0]:?linuxsplit binary}"); secs=${args[1]:?seconds}
out=${args[2]:-verification/soak-$(date +%Y%m%d-%H%M%S)}
repo=$(cd "$(dirname "$0")/../.." && pwd)
case "$out" in /*) ;; *) out="$repo/$out" ;; esac
here=$(cd "$(dirname "$0")" && pwd)

env_vars=(-u DISPLAY -u WAYLAND_DISPLAY)
if [ $gpu = yes ]; then
  if [ "${LINUXSPLIT_SOAK_GPU_APPROVED:-}" != yes ]; then
    echo "GPU-backed soak refused: long GPU-intensive tests need the owner's approval (set LINUXSPLIT_SOAK_GPU_APPROVED=yes)." >&2
    exit 3
  fi
  env_vars+=(LINUXSPLIT_SOAK_MIN_FREE_VRAM_MIB="${LINUXSPLIT_SOAK_MIN_FREE_VRAM_MIB:-1024}")
else
  env_vars+=(KWIN_COMPOSE=Q XWAYLAND_NO_GLAMOR=1 LIBGL_ALWAYS_SOFTWARE=1 __GLX_VENDOR_LIBRARY_NAME=mesa)
  [ -r /usr/share/glvnd/egl_vendor.d/50_mesa.json ] && \
    env_vars+=(__EGL_VENDOR_LIBRARY_FILENAMES=/usr/share/glvnd/egl_vendor.d/50_mesa.json)
fi

mkdir -p "$out/home"
cat > "$out/inner.sh" <<EOF
#!/usr/bin/env bash
export HOME="$out/home" XDG_CONFIG_HOME="$out/home/.config" XDG_DATA_HOME="$out/home/.local/share" \
       XDG_STATE_HOME="$out/home/.local/state" XDG_CACHE_HOME="$out/home/.cache"
cd "$repo"
"$bin" --benchmark "$secs" "$out/result.json" soak > "$out/app.log" 2>&1 &
app=\$!
sleep 2
xw=\$(pgrep -P \$PPID -x Xwayland | head -1)
"$here/resource-sampler.sh" "$out/resources.csv" 10 \$app \$PPID \${xw:-} &
wait \$app; code=\$?
echo "exit \$code" >> "$out/app.log"
wait
EOF
chmod +x "$out/inner.sh"
echo "soak: $secs s, gpu=$gpu, output $out"
env "${env_vars[@]}" dbus-run-session -- kwin_wayland --virtual --xwayland --width 1280 --height 900 \
  --exit-with-session "$out/inner.sh" > "$out/kwin.log" 2>&1 || true
tail -1 "$out/app.log"
