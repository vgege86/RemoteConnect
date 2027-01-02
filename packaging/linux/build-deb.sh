#!/usr/bin/env bash
# Crea el paquete para Debian y Ubuntu: build-deb.sh <versión> <carpeta publicada> <paquete.deb>
set -euo pipefail

version=$1 publish=$2 output=$3
here=$(cd "$(dirname "$0")" && pwd)
root=$(mktemp -d)
trap 'rm -rf "$root"' EXIT
chmod 755 "$root"

install -Dm755 "$publish/RemoteConnect" "$root/usr/lib/remoteconnect/RemoteConnect"
install -Dm644 "$here/remoteconnect.desktop" "$root/usr/share/applications/remoteconnect.desktop"
install -Dm644 "$here/../../src/RemoteConnect/Assets/icon.png" "$root/usr/share/icons/hicolor/256x256/apps/remoteconnect.png"
install -Dm644 "$publish/THIRD-PARTY-NOTICES.txt" "$root/usr/share/doc/remoteconnect/THIRD-PARTY-NOTICES.txt"
mkdir -p "$root/usr/bin" "$root/DEBIAN" "$root/usr/share/doc/remoteconnect"
cat > "$root/usr/share/doc/remoteconnect/copyright" <<COPYRIGHT
Format: https://www.debian.org/doc/packaging-manuals/copyright-format/1.0/
Source: https://github.com/vgege86/RemoteConnect
Comment: Las licencias de los componentes de otros autores están en THIRD-PARTY-NOTICES.txt, junto a este fichero.

Files: *
Copyright: 2026-2027 vgege86
License: GPL-3
 On Debian systems, the full text of the GNU General Public License version 3
 can be found in /usr/share/common-licenses/GPL-3.
 .
 Additional permission under section 7: see THIRD-PARTY-NOTICES.txt.
COPYRIGHT
ln -s ../lib/remoteconnect/RemoteConnect "$root/usr/bin/remoteconnect"

cat > "$root/DEBIAN/control" <<CONTROL
Package: remoteconnect
Version: $version
Architecture: amd64
Maintainer: RemoteConnect <noreply@github.com>
Homepage: https://github.com/vgege86/RemoteConnect
Section: net
Priority: optional
Installed-Size: $(du -sk "$root/usr" | cut -f1)
Depends: libc6, libstdc++6, libx11-6, libice6, libsm6, libfontconfig1, libxss1, libicu78 | libicu76 | libicu74 | libicu72 | libicu70
Recommends: freerdp3-x11, libgtk-3-0t64 | libgtk-3-0
Description: Gestor de conexiones de Escritorio remoto, VNC y SSH
 Conexiones agrupadas por clientes, con las credenciales guardadas y cifradas,
 sesiones en pestañas, túneles SSH y transferencia de ficheros por SFTP.
CONTROL

dpkg-deb --root-owner-group --build "$root" "$output"
