#!/bin/bash
# Build the "clean" luci-app-openclash IPK from the upstream 0.48.002 source tree.
# Clean = upstream source with the minimal MihomoBridge conflict removals:
#   1. subscription auto-update cron removed (MihomoBridge owns subscription polling)
#   2. auto-restart cron removed (OpenClash must not restart on its own)
#   3. config_overwrite download cron disabled (would restart OpenClash and overwrite config)
#   4. custom overwrite script execution disabled (injection rules live in mihomo_bridge UCI)
#   5. after OpenClash rebuilds the final config on start, a delayed trigger asks
#      MihomoBridge to re-apply its injections immediately
#   6. watchdog subscription auto-update forced off (covers config_auto_update_mode=1)
# Package control scripts are also hardened so reinstall/removal never deletes
# /etc/openclash or /etc/config/openclash.
set -euo pipefail

ROOT="${ROOT:-/mnt/g/Projects/OpenWRT/ClashProxy}"
SRC="$ROOT/vendor/OpenClash/luci-app-openclash"
VER="0.48.002-clean1"
# Separate cache-busting token for browser assets so UI fixes are picked up even
# when the package version must stay unchanged on a running device.
ASSET_VER="${VER}-r3"
OUT="${OUT:-$ROOT/build/ipk}"
WORK="$ROOT/build/openclash-clean"

if [ ! -d "$SRC/root" ]; then
    echo "upstream source not found: $SRC" >&2
    exit 1
fi

rm -rf "$WORK"
mkdir -p "$WORK/pkg/CONTROL" "$OUT"

# ---- data tree ----
cp -a "$SRC/root/." "$WORK/pkg/"
mkdir -p "$WORK/pkg/usr/lib/lua/luci"
cp -a "$SRC/luasrc/." "$WORK/pkg/usr/lib/lua/luci/"

# Replace @OPENCLASH_VERSION@ token (browser asset cache keys) with package version
find "$WORK/pkg/usr/lib/lua/luci" -type f \( -name "*.lua" -o -name "*.htm" \) \
    -exec sed -i "s|@OPENCLASH_VERSION@|$ASSET_VER|g" {} +

# ---- compile zh-cn .lmo ----
PO2LMO=""
if command -v clang >/dev/null 2>&1; then
    clang -O2 -I "$SRC/tools/po2lmo/src" -o "$WORK/po2lmo" \
        "$SRC/tools/po2lmo/src/po2lmo.c" \
        "$SRC/tools/po2lmo/src/template_lmo.c" >/dev/null 2>&1 || true
    [ -x "$WORK/po2lmo" ] && PO2LMO="$WORK/po2lmo"
fi
[ -z "$PO2LMO" ] && PO2LMO="$SRC/tools/po2lmo/src/po2lmo"
mkdir -p "$WORK/pkg/usr/lib/lua/luci/i18n"
"$PO2LMO" "$SRC/po/zh-cn/openclash.zh-cn.po" \
    "$WORK/pkg/usr/lib/lua/luci/i18n/openclash.zh-cn.lmo"

# ---- permissions ----
chmod 0755 "$WORK/pkg/etc/init.d/openclash"
chmod -R 0755 "$WORK/pkg/usr/share/openclash"

# ---- control metadata ----
SIZE_KB=$(du -sk "$WORK/pkg" | cut -f1)
cat > "$WORK/pkg/CONTROL/control" <<EOF
Package: luci-app-openclash
Version: $VER
Depends: libc, dnsmasq-full, bash, curl, ca-bundle, ip-full, ruby, ruby-yaml, kmod-tun, unzip
Source: package/luci-app-openclash
Section: opt
Maintainer: vernesong
Architecture: all
Installed-Size: $SIZE_KB
Description:  A LuCI support for clash (MihomoBridge clean build, upstream $VER)
EOF

# ---- control scripts (hardened) ----
cat > "$WORK/pkg/CONTROL/preinst" <<'EOF'
#!/bin/sh
# [mihomo-bridge clean] Backup only the UCI config; do not copy /etc/openclash to /tmp.
if [ -f "/etc/config/openclash" ] && [ ! -f "/tmp/openclash.bak" ]; then
    cp -f "/etc/config/openclash" "/tmp/openclash.bak" >/dev/null 2>&1
fi
exit 0
EOF

cat > "$WORK/pkg/CONTROL/postinst" <<'EOF'
#!/bin/sh
[ "${IPKG_NO_SCRIPT}" = "1" ] && exit 0
. ${IPKG_INSTROOT}/lib/functions.sh
default_postinst $0 $@
EOF

cat > "$WORK/pkg/CONTROL/prerm" <<'EOF'
#!/bin/sh
. ${IPKG_INSTROOT}/lib/functions.sh
default_prerm $0 $@
EOF

cat > "$WORK/pkg/CONTROL/postrm" <<'EOF'
#!/bin/sh
# [mihomo-bridge clean] Never delete /etc/config/openclash or /etc/openclash here:
# they hold the subscription config and the running core. Only temp files are cleaned.
rm -rf /tmp/openclash.log >/dev/null 2>&1
rm -rf /tmp/openclash_start.log >/dev/null 2>&1
rm -rf /tmp/openclash.change >/dev/null 2>&1
rm -rf /tmp/openclash_version_history.json >/dev/null 2>&1
rm -rf /tmp/openclash_cdn_info.json >/dev/null 2>&1
rm -rf /tmp/openclash_tpl_cache >/dev/null 2>&1
rm -rf /tmp/etc/openclash >/dev/null 2>&1
rm -rf /tmp/openclash_announcement >/dev/null 2>&1
rm -rf /tmp/oix* >/dev/null 2>&1
rm -f /etc/nginx/conf.d/openclash.conf >/dev/null 2>&1
rm -f /etc/nginx/conf.d/openclash.locations >/dev/null 2>&1
[ -x /etc/init.d/nginx ] && /etc/init.d/nginx reload >/dev/null 2>&1
uci -q delete firewall.openclash
uci -q commit firewall
[ -f "/etc/config/ucitrack" ] && {
    uci -q delete ucitrack.@openclash[-1]
    uci -q commit ucitrack
}
rm -rf /tmp/luci-indexcache /tmp/luci-indexcache.* /var/luci-indexcache /var/luci-indexcache.* >/dev/null 2>&1
rm -rf /tmp/luci-modulecache /var/luci-modulecache >/dev/null 2>&1
exit 0
EOF
chmod 0755 "$WORK/pkg/CONTROL/preinst" "$WORK/pkg/CONTROL/postinst" \
    "$WORK/pkg/CONTROL/prerm" "$WORK/pkg/CONTROL/postrm"

# ---- save the source diff as a build record ----
( cd "$ROOT/vendor/OpenClash" && git diff > "$WORK/source-changes.patch" ) || true

# ---- pack (Kwrt 25.12 opkg: gzip outer tar) ----
OUT_FILE="$OUT/luci-app-openclash_${VER}_all.ipk"
sh "$ROOT/scripts/ipkg-build" "$WORK/pkg" "$OUT_FILE"

echo "version: $VER"
echo "source changes:"
( cd "$ROOT/vendor/OpenClash" && git diff --stat ) || true
echo "output: $OUT_FILE"
