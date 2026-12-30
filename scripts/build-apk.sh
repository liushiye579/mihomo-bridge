#!/bin/bash
# Build OpenWrt 25.12 .apk packages (apk-tools 3 format) from the same trees
# that the IPK build uses.
#
# Prerequisites:
#   - scripts/build.sh has produced build/out/mihomo-bridge
#   - scripts/build-openclash-clean.sh has produced build/openclash-clean/pkg
#   - an apk-tools 3 host binary, e.g. /opt/apktools/sbin/apk.static extracted
#     from Alpine's apk-tools-static package (see README).
#   Override the binary with APK=/path/to/apk.
#
# Usage: bash scripts/build-apk.sh
set -euo pipefail

ROOT="${ROOT:-$(cd "$(dirname "$0")/.." && pwd)}"
APK="${APK:-/opt/apktools/sbin/apk.static}"
OUT="${OUT:-$ROOT/build/apk}"
HOMEPAGE="${HOMEPAGE:-https://github.com/liushiye579/mihomo-bridge}"
MAINTAINER="${MAINTAINER:-mihomo-bridge}"
VERSION="0.1.1"

if ! "$APK" --version >/dev/null 2>&1; then
    echo "apk-tools 3 not found at: $APK (set APK=/path/to/apk)" >&2
    exit 1
fi

# Stage on a native filesystem: NTFS (WSL drvfs) reports 0777 for every file,
# which would otherwise be baked into the packages.
WORK="${WORK:-$(mktemp -d "${TMPDIR:-/tmp}/mihomo-bridge-apk.XXXXXX")}"
trap 'rm -rf "$WORK"' EXIT
mkdir -p "$WORK" "$OUT"

# ---- helpers ---------------------------------------------------------------

# write OpenWrt-style metadata files into the package tree
# usage: write_metadata <data_dir> <pkg> [conffile ...]
write_metadata() {
    local dir="$1" pkg="$2"
    shift 2
    mkdir -p "$dir/lib/apk/packages"
    (
        cd "$dir"
        find . \( -path ./lib/apk -o -path ./CONTROL \) -prune -o \
            \( -type f -o -type l \) -print |
            sed 's|^\./|/|' | LC_ALL=C sort > "$dir/lib/apk/packages/$pkg.list"
    )
    if [ "$#" -gt 0 ]; then
        : > "$dir/lib/apk/packages/$pkg.conffiles"
        : > "$dir/lib/apk/packages/$pkg.conffiles_static"
        for f in "$@"; do
            echo "$f" >> "$dir/lib/apk/packages/$pkg.conffiles"
            if [ -f "$dir$f" ]; then
                echo "$f $(sha256sum "$dir$f" | cut -d' ' -f1)" \
                    >> "$dir/lib/apk/packages/$pkg.conffiles_static"
            fi
        done
    fi
}

# usage: mkpkg <data_dir> <scripts_dir> <output.apk> <name> <version> <arch> <license> <depends> <description>
mkpkg() {
    local data="$1" scripts="$2" out="$3"
    local name="$4" version="$5" arch="$6" license="$7" deps="$8" desc="$9"
    local args=(
        --info "name:$name"
        --info "version:$version"
        --info "description:$desc"
        --info "arch:$arch"
        --info "license:$license"
        --info "origin:$name"
        --info "url:$HOMEPAGE"
        --info "maintainer:$MAINTAINER"
    )
    [ -n "$deps" ] && args+=(--info "depends:$deps")
    local s
    for s in post-install pre-deinstall post-deinstall; do
        if [ -f "$scripts/$s" ]; then
            chmod 0755 "$scripts/$s"
            args+=(--script "$s:$scripts/$s")
        fi
    done
    "$APK" mkpkg "${args[@]}" --files "$data" --output "$out"
    echo "built: $out"
}

# ---- mihomo-bridge (aarch64 binary + procd service) ------------------------

D="$WORK/mihomo-bridge"
S="$WORK/scripts-mihomo-bridge"
mkdir -p "$D" "$S" "$D/usr/bin" "$D/lib/upgrade/keep.d"
cp -a "$ROOT/package/mihomo-bridge/files/." "$D/"
install -m 0755 "$ROOT/build/out/mihomo-bridge" "$D/usr/bin/mihomo-bridge"
mkdir -p "$D/usr/share/mihomo-bridge"
echo "$VERSION" > "$D/usr/share/mihomo-bridge/version"
echo '/etc/config/mihomo_bridge' > "$D/lib/upgrade/keep.d/mihomo-bridge"

cat > "$S/post-install" <<'EOF'
#!/bin/sh
[ -n "${IPKG_INSTROOT}" ] && exit 0
grep -qxF '/etc/config/mihomo_bridge' /etc/sysupgrade.conf || echo '/etc/config/mihomo_bridge' >> /etc/sysupgrade.conf
if [ -x /etc/init.d/mihomo_bridge ]; then
    /etc/init.d/mihomo_bridge enable >/dev/null 2>&1
    /etc/init.d/mihomo_bridge restart >/dev/null 2>&1
fi
exit 0
EOF
cat > "$S/pre-deinstall" <<'EOF'
#!/bin/sh
[ -n "${IPKG_INSTROOT}" ] && exit 0
if [ -x /etc/init.d/mihomo_bridge ]; then
    /etc/init.d/mihomo_bridge stop >/dev/null 2>&1
    /etc/init.d/mihomo_bridge disable >/dev/null 2>&1
fi
exit 0
EOF
# Explicit modes: the build may run on a filesystem (e.g. NTFS via drvfs) that
# reports 0777 for every file and would otherwise bake that into the package.
find "$D" -type d -exec chmod 0755 {} +
find "$D" -type f -exec chmod 0644 {} +
chmod 0755 "$D/usr/bin/mihomo-bridge" "$D/etc/init.d/mihomo_bridge"
write_metadata "$D" mihomo-bridge /etc/config/mihomo_bridge
mkpkg "$D" "$S" "$OUT/mihomo-bridge-${VERSION}-r1.apk" \
    mihomo-bridge "${VERSION}-r1" aarch64_cortex-a53 MIT \
    "ca-certificates libopenssl3" \
    "Standalone procd service that pulls the OpenClash subscription, applies UCI-driven YAML overrides, and hot-reloads Mihomo without restarting OpenClash."

# ---- luci-app-mihomo-bridge (LuCI pages) -----------------------------------

D="$WORK/luci-app-mihomo-bridge"
S="$WORK/scripts-luci-mihomo-bridge"
mkdir -p "$D" "$S"
cp -a "$ROOT/package/luci-app-mihomo-bridge/files/." "$D/"

cat > "$S/post-install" <<'EOF'
#!/bin/sh
[ -n "${IPKG_INSTROOT}" ] && exit 0
rm -rf /tmp/luci-indexcache /tmp/luci-indexcache.* /tmp/luci-modulecache \
       /var/luci-indexcache /var/luci-indexcache.* /var/luci-modulecache >/dev/null 2>&1
exit 0
EOF
cat > "$S/post-deinstall" <<'EOF'
#!/bin/sh
[ -n "${IPKG_INSTROOT}" ] && exit 0
rm -rf /tmp/luci-indexcache /tmp/luci-indexcache.* /tmp/luci-modulecache \
       /var/luci-indexcache /var/luci-indexcache.* /var/luci-modulecache >/dev/null 2>&1
exit 0
EOF
find "$D" -type d -exec chmod 0755 {} +
find "$D" -type f -exec chmod 0644 {} +
write_metadata "$D" luci-app-mihomo-bridge
mkpkg "$D" "$S" "$OUT/luci-app-mihomo-bridge-${VERSION}-r1.apk" \
    luci-app-mihomo-bridge "${VERSION}-r1" noarch MIT \
    "luci-base rpcd" \
    "Independent LuCI interface for MihomoBridge UCI configuration, status viewing and manual update triggering."

# ---- luci-app-openclash (clean build tree from build-openclash-clean.sh) ----

OCP="$ROOT/build/openclash-clean/pkg"
if [ ! -d "$OCP/usr" ]; then
    echo "missing $OCP, run scripts/build-openclash-clean.sh first" >&2
    exit 1
fi
OC_VER="0.48.002-clean1"
# apk-tools does not accept "-clean1" inside a version string, use 0.48.002a instead.
OC_APK_VER="0.48.002a"
D="$WORK/luci-app-openclash"
S="$WORK/scripts-luci-app-openclash"
mkdir -p "$D" "$S" "$D/lib/upgrade/keep.d"
cp -a "$OCP/." "$D/"
rm -rf "$D/CONTROL"
echo '/etc/config/openclash' > "$D/lib/upgrade/keep.d/luci-app-openclash"

# Same wrappers OpenWrt's package-pack.mk generates for apk maintainer scripts.
cat > "$S/post-install" <<'EOF'
#!/bin/sh
[ "${IPKG_NO_SCRIPT}" = "1" ] && exit 0
[ -s "${IPKG_INSTROOT}/lib/functions.sh" ] || exit 0
. "${IPKG_INSTROOT}/lib/functions.sh"
export root="${IPKG_INSTROOT}"
export pkgname="luci-app-openclash"
default_postinst
EOF
cat > "$S/pre-deinstall" <<'EOF'
#!/bin/sh
[ -s "${IPKG_INSTROOT}/lib/functions.sh" ] || exit 0
. "${IPKG_INSTROOT}/lib/functions.sh"
export root="${IPKG_INSTROOT}"
export pkgname="luci-app-openclash"
default_prerm
EOF
if [ -f "$OCP/CONTROL/postrm" ]; then
    cp "$OCP/CONTROL/postrm" "$S/post-deinstall"
fi
find "$D" -type d -exec chmod 0755 {} +
find "$D" -type f -exec chmod 0644 {} +
chmod 0755 "$D/etc/init.d/openclash"
[ -d "$D/usr/share/openclash" ] && find "$D/usr/share/openclash" -type f -exec chmod 0755 {} +
write_metadata "$D" luci-app-openclash /etc/config/openclash /etc/openclash/custom/
mkpkg "$D" "$S" "$OUT/luci-app-openclash-${OC_APK_VER}-r1.apk" \
    luci-app-openclash "${OC_APK_VER}-r1" noarch MIT \
    "libc dnsmasq-full bash curl ca-bundle ip-full ruby ruby-yaml kmod-tun unzip" \
    "A LuCI support for clash (MihomoBridge clean build, upstream 0.48.002)"

echo "=== apk packages ==="
ls -lh "$OUT"
