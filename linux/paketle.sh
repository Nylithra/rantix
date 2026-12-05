#!/usr/bin/env bash
# Linux (x64) paketleri: rantix_<sürüm>_amd64.deb ve rantix-linux-x64.tar.gz
# Kullanım: linux/paketle.sh <sürüm> <çıktı-klasörü>
set -euo pipefail
VER="${1:?sürüm}"; OUT="$(realpath -m "${2:?çıktı}")"
HERE="$(cd "$(dirname "$0")" && pwd)"
export AVALONIA_TELEMETRY_OPTOUT=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
PUB="$OUT/pub"
rm -rf "$PUB" && mkdir -p "$OUT"
dotnet publish "$HERE/rantix-linux.csproj" -c Release -r linux-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none \
  -p:Version="$VER" -o "$PUB"

DESKTOP='[Desktop Entry]
Type=Application
Name=rantix
Comment=Bilgisayarlar arası mesaj ve dosya gönderimi
Exec=rantix
Icon=rantix
Terminal=false
Categories=Network;FileTransfer;InstantMessaging;
StartupWMClass=rantix'

# ---- .deb
D="$OUT/deb"; rm -rf "$D"
install -Dm755 "$PUB/rantix" "$D/opt/rantix/rantix"
mkdir -p "$D/usr/bin" && ln -s /opt/rantix/rantix "$D/usr/bin/rantix"
install -Dm644 "$HERE/Assets/rantix.png" "$D/usr/share/icons/hicolor/256x256/apps/rantix.png"
mkdir -p "$D/usr/share/applications" && printf '%s\n' "$DESKTOP" > "$D/usr/share/applications/rantix.desktop"
mkdir -p "$D/DEBIAN"
cat > "$D/DEBIAN/control" <<CTL
Package: rantix
Version: ${VER#v}
Architecture: amd64
Maintainer: rantix
Depends: libc6, libx11-6, libice6, libsm6, libfontconfig1
Recommends: x11-utils, libnotify-bin, libxss1, xdg-user-dirs
Section: net
Priority: optional
Description: rantix - bilgisayarlar arasi mesaj ve dosya gonderimi
 PC ID ile esleme, uctan uca sifreli mesajlasma, dosya gonderimi,
 gruplar ve "ne yapiyor" durumu. Windows surumuyle uyumludur.
CTL
dpkg-deb --root-owner-group --build "$D" "$OUT/rantix_${VER#v}_amd64.deb"

# ---- tar.gz (kurulumsuz): ./rantix ya da ./kur.sh
T="$OUT/tar/rantix"; rm -rf "$OUT/tar"; mkdir -p "$T"
install -m755 "$PUB/rantix" "$T/rantix"
install -m644 "$HERE/Assets/rantix.png" "$T/rantix.png"
cat > "$T/kur.sh" <<'KUR'
#!/usr/bin/env bash
# Kullanıcı için kurar (sudo gerekmez): ~/.local/bin/rantix ve uygulama menüsü kısayolu
set -e
cd "$(dirname "$0")"
mkdir -p ~/.local/bin ~/.local/share/applications ~/.local/share/icons/hicolor/256x256/apps
install -m755 rantix ~/.local/bin/rantix
install -m644 rantix.png ~/.local/share/icons/hicolor/256x256/apps/rantix.png
cat > ~/.local/share/applications/rantix.desktop <<DSK
[Desktop Entry]
Type=Application
Name=rantix
Comment=Bilgisayarlar arası mesaj ve dosya gönderimi
Exec=$HOME/.local/bin/rantix
Icon=rantix
Terminal=false
Categories=Network;FileTransfer;InstantMessaging;
StartupWMClass=rantix
DSK
echo "rantix kuruldu. Uygulama menüsünden açabilirsiniz."
KUR
chmod +x "$T/kur.sh"
tar -C "$OUT/tar" -czf "$OUT/rantix-linux-x64.tar.gz" rantix
rm -rf "$PUB" "$D" "$OUT/tar"
ls -la "$OUT"
