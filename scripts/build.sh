#!/bin/bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
DOTNET_DIR="${DOTNET_DIR:-/opt/dotnet}"
SDK_ARCHIVE="$ROOT/build/dotnet-sdk-11.0.101-linux-x64.tar.gz"
OUT="$ROOT/build/out"
PKG_ROOT="$ROOT/build/pkg"

if [ ! -x "$DOTNET_DIR/dotnet" ]; then
    echo "Installing .NET SDK from $SDK_ARCHIVE"
    if [ ! -f "$SDK_ARCHIVE" ]; then
        echo "SDK archive not found: $SDK_ARCHIVE" >&2
        exit 1
    fi
    sudo mkdir -p "$DOTNET_DIR"
    sudo tar -xzf "$SDK_ARCHIVE" -C "$DOTNET_DIR"
fi

export DOTNET_ROOT="$DOTNET_DIR"
export PATH="$DOTNET_DIR:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

# Cross-linking aarch64 musl from x86_64 host requires lld + aarch64 musl sysroot
TOOLCHAIN="${TOOLCHAIN:-/opt/aarch64-linux-musl-cross}"
if [ ! -d "$TOOLCHAIN/aarch64-linux-musl/lib" ]; then
    echo "aarch64 musl sysroot missing: $TOOLCHAIN" >&2
    echo "extract aarch64-linux-musl-cross.tgz into /opt first" >&2
    exit 1
fi
if ! command -v ld.lld >/dev/null 2>&1; then
    sudo apt-get update -qq
    sudo DEBIAN_FRONTEND=noninteractive apt-get install -y -qq lld
fi
sudo mkdir -p /opt/mb-bin
sudo tee /opt/mb-bin/clang >/dev/null <<WRAP
#!/bin/bash
TOOLCHAIN="$TOOLCHAIN"
args=()
for a in "\$@"; do
    case "\$a" in
        -fuse-ld=*) args+=("-fuse-ld=lld") ;;
        *) args+=("\$a") ;;
    esac
done
args+=("--sysroot=\$TOOLCHAIN/aarch64-linux-musl" "-Wl,-z,nostart-stop-gc")
for d in "\$TOOLCHAIN"/lib/gcc/aarch64-linux-musl/*/; do
    args+=("-L\${d%/}")
done
exec /usr/bin/clang "\${args[@]}"
WRAP
sudo chmod 0755 /opt/mb-bin/clang
sudo ln -sf "$TOOLCHAIN/bin/aarch64-linux-musl-objcopy" /opt/mb-bin/objcopy
sudo ln -sf "$TOOLCHAIN/bin/aarch64-linux-musl-strip" /opt/mb-bin/strip
# lld resolves crtbeginS.o/crtendS.o relative to sysroot, not -L paths
sudo cp -n "$TOOLCHAIN"/lib/gcc/aarch64-linux-musl/*/{crtbeginT.o,crtbeginS.o,crtendS.o,crtbegin.o,crtend.o,libgcc.a,libgcc_eh.a} \
    "$TOOLCHAIN/aarch64-linux-musl/lib/" 2>/dev/null || true
export PATH="/opt/mb-bin:$PATH"

echo "=== publishing linux-musl-arm64 Native AOT ==="
dotnet restore "$ROOT/src/MihomoBridge/MihomoBridge.csproj" -r linux-musl-arm64 --nologo >/dev/null
rm -rf "$ROOT/src/MihomoBridge/obj/Release/net11.0/linux-musl-arm64/native" \
       "$ROOT/src/MihomoBridge/bin/Release/net11.0/linux-musl-arm64/native"
dotnet publish "$ROOT/src/MihomoBridge/MihomoBridge.csproj" \
    -c Release -r linux-musl-arm64 -o "$OUT" --nologo

BIN="$OUT/mihomo-bridge"
if [ ! -f "$BIN" ]; then
    echo "AOT binary not produced" >&2
    exit 1
fi
echo "=== binary info ==="
ls -lh "$BIN"
readelf -h "$BIN" | grep -E 'Class:|Machine:|OS/ABI:' || true
file "$BIN" || true

rm -rf "$PKG_ROOT"
mkdir -p "$PKG_ROOT/mihomo-bridge/CONTROL" "$PKG_ROOT/mihomo-bridge/usr/bin" \
         "$PKG_ROOT/luci-app-mihomo-bridge/CONTROL"

cp -a "$ROOT/package/mihomo-bridge/files/." "$PKG_ROOT/mihomo-bridge/"
install -m 0755 "$BIN" "$PKG_ROOT/mihomo-bridge/usr/bin/mihomo-bridge"

cat > "$PKG_ROOT/mihomo-bridge/CONTROL/control" <<'EOF'
Package: mihomo-bridge
Version: 0.1.1-1
Architecture: aarch64_cortex-a53
Maintainer: local
Section: net
Priority: optional
Depends: ca-certificates, libopenssl3
Description: Standalone procd service that pulls the OpenClash subscription,
 applies UCI-driven YAML overrides, and hot-reloads Mihomo without restarting
 OpenClash.
EOF

cat > "$PKG_ROOT/mihomo-bridge/CONTROL/postinst" <<'EOF'
#!/bin/sh
[ -n "${IPKG_INSTROOT}" ] && exit 0
grep -qxF '/etc/config/mihomo_bridge' /etc/sysupgrade.conf || echo '/etc/config/mihomo_bridge' >> /etc/sysupgrade.conf
# Enable and (re)start the service so a fresh install works without manual steps.
if [ -x /etc/init.d/mihomo_bridge ]; then
    /etc/init.d/mihomo_bridge enable >/dev/null 2>&1
    /etc/init.d/mihomo_bridge restart >/dev/null 2>&1
fi
exit 0
EOF
chmod 0755 "$PKG_ROOT/mihomo-bridge/CONTROL/postinst"

cp -a "$ROOT/package/luci-app-mihomo-bridge/files/." "$PKG_ROOT/luci-app-mihomo-bridge/"
cat > "$PKG_ROOT/luci-app-mihomo-bridge/CONTROL/postinst" <<'EOF'
#!/bin/sh
[ -n "${IPKG_INSTROOT}" ] && exit 0
# Drop cached LuCI menus so the new pages show up without restarting uhttpd.
rm -rf /tmp/luci-indexcache /tmp/luci-indexcache.* /tmp/luci-modulecache \
       /var/luci-indexcache /var/luci-indexcache.* /var/luci-modulecache >/dev/null 2>&1
exit 0
EOF
chmod 0755 "$PKG_ROOT/luci-app-mihomo-bridge/CONTROL/postinst"
cat > "$PKG_ROOT/luci-app-mihomo-bridge/CONTROL/control" <<'EOF'
Package: luci-app-mihomo-bridge
Version: 0.1.1-1
Architecture: all
Maintainer: local
Section: luci
Priority: optional
Depends: luci-base, rpcd
Description: Independent LuCI interface for MihomoBridge UCI configuration,
 status viewing and manual update triggering. Does not depend on
 luci-app-openclash.
EOF

find "$PKG_ROOT" -type f -exec chmod 0644 {} +
chmod 0755 "$PKG_ROOT/mihomo-bridge/usr/bin/mihomo-bridge" "$PKG_ROOT/mihomo-bridge/etc/init.d/mihomo_bridge"
chmod 0755 "$PKG_ROOT/mihomo-bridge/CONTROL/postinst" "$PKG_ROOT/luci-app-mihomo-bridge/CONTROL/postinst"

mkdir -p "$ROOT/build/ipk"
"$SCRIPT_DIR/ipkg-build" "$PKG_ROOT/mihomo-bridge" "$ROOT/build/ipk/mihomo-bridge_0.1.1-1_aarch64_cortex-a53.ipk"
"$SCRIPT_DIR/ipkg-build" "$PKG_ROOT/luci-app-mihomo-bridge" "$ROOT/build/ipk/luci-app-mihomo-bridge_0.1.1-1_all.ipk"
echo "=== done ==="
ls -lh "$ROOT/build/ipk"
