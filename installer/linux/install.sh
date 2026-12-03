#!/bin/sh
# MangaJaNai GUI (Linux tarball) installer.
#
# Run from inside the extracted folder: `./install.sh`. On RTX 30 series and newer TensorRT is optional
# and off by default (CUDA runs every default model on its built-in kernels): `./install.sh --tensorrt`
# installs it, for custom models they can't run, and `./install.sh --no-tensorrt` leaves it out from
# now on. It does NOT move the folder - it registers the in-place tree with your desktop:
#   - a launcher symlink in ~/.local/bin (mangajanai-gui)
#   - a .desktop menu entry (~/.local/share/applications)
# then installs the components for the detected GPU (the default models, and TensorRT where the GPU needs it)
# into the tree. The tree stays writable, so the in-app updater and component manager keep working.
# Uninstall with ./uninstall.sh (the tree itself is removed by deleting it).
set -eu

HERE="$(cd "$(dirname "$0")" && pwd)"
auto="--auto"
[ "${1:-}" = "--no-tensorrt" ] && auto="--auto --exclude tensorrt"
[ "${1:-}" = "--tensorrt" ] && auto="--auto --include tensorrt"
APP="$HERE/MangaJaNaiConverterGui"
BIN="${XDG_BIN_HOME:-$HOME/.local/bin}"
APPS="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
ICONS="${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor/256x256/apps"

if [ ! -x "$APP" ]; then
    echo "error: MangaJaNai GUI not found at $APP (run this from the extracted folder)" >&2
    exit 1
fi

mkdir -p "$BIN" "$APPS" "$ICONS"
ln -sf "$APP" "$BIN/mangajanai-gui"

icon_line="Icon=mangajanai-gui"
if [ -f "$HERE/mangajanai-gui.png" ]; then
    cp -f "$HERE/mangajanai-gui.png" "$ICONS/mangajanai-gui.png"
else
    icon_line=""
fi

cat > "$APPS/mangajanai-gui.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=MangaJaNai GUI
Comment=Upscale manga and images with ONNX models on NVIDIA GPUs (CUDA)
Exec=$APP
TryExec=$APP
Path=$HERE
$icon_line
Terminal=false
Categories=Graphics;
StartupNotify=true
EOF
update-desktop-database "$APPS" 2>/dev/null || true

echo "Installed:"
echo "  launcher : $BIN/mangajanai-gui  ->  $APP"
echo "  menu     : $APPS/mangajanai-gui.desktop"
echo
case "$auto" in
    *--include*) echo "Installing the components for this GPU (the default models and TensorRT)..." ;;
    *) echo "Installing the components for this GPU (the default models, and TensorRT where the GPU needs it)..." ;;
esac
# shellcheck disable=SC2086
"$HERE/MangaJaNaiUpdater" $auto || echo "Component install failed; MangaJaNai GUI offers it again on first launch."
echo
case ":$PATH:" in
    *":$BIN:"*) ;;
    *) echo "NOTE: $BIN is not on your PATH; add it to use 'mangajanai-gui' from a shell." ;;
esac
echo "Launch 'MangaJaNai GUI' from your application menu, or: $APP"
