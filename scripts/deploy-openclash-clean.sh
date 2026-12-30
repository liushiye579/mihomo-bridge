#!/bin/sh
# Replace stock luci-app-openclash with the MihomoBridge clean build (0.48.002-clean1)
# and upgrade the mihomo-bridge binary (target-hash-aware fingerprint).
# Run on the router: sh /tmp/oc_clean/deploy-openclash-clean.sh /tmp/oc_clean
set -u
IPK_DIR="${1:-/tmp/oc_clean}"
OC_IPK="$IPK_DIR/luci-app-openclash_0.48.002-clean1_all.ipk"
MB_BIN="$IPK_DIR/mihomo-bridge"
[ -f "$OC_IPK" ] || { echo "missing $OC_IPK"; exit 1; }
[ -f "$MB_BIN" ] || { echo "missing $MB_BIN"; exit 1; }

STAMP=$(date +%Y%m%d_%H%M%S)
BK=/root/openclash_clean_backup_$STAMP
mkdir -p "$BK"
ORIG_SCRIPT_SRC=/root/mihomo_bridge_backup_20261231_004013/openclash_custom_overwrite.sh.orig

echo "=== [1/9] restore original custom overwrite script (clean package disables its execution) ==="
if [ -f "$ORIG_SCRIPT_SRC" ]; then
    cp -a "$ORIG_SCRIPT_SRC" /etc/openclash/custom/openclash_custom_overwrite.sh
    chmod 0755 /etc/openclash/custom/openclash_custom_overwrite.sh
    echo "restored original overwrite script ($(wc -c < /etc/openclash/custom/openclash_custom_overwrite.sh) bytes)"
fi

echo "=== [2/9] backup runtime data -> $BK ==="
cp -a /etc/config/openclash "$BK/openclash.uci"
cp -a /etc/openclash "$BK/openclash_dir"
cp -a /usr/share/openclash "$BK/usr_share_openclash"
cp -a /www/luci-static/resources/openclash "$BK/www_openclash"
cp -a /etc/config/mihomo_bridge "$BK/mihomo_bridge.uci"
cp -a /etc/init.d/openclash "$BK/initd_openclash"
cp -a /usr/bin/mihomo-bridge "$BK/mihomo-bridge.old"
[ -f /etc/crontabs/root ] && cp -a /etc/crontabs/root "$BK/crontab.root"
cp -a /usr/lib/opkg/info/luci-app-openclash.* "$BK/" 2>/dev/null
tar -cf "$BK/luci_files.tar" $(grep "^/usr/lib/lua/luci/\|^/usr/share/rpcd/\|^/usr/share/ucitrack/\|^/etc/uci-defaults/" /usr/lib/opkg/info/luci-app-openclash.list 2>/dev/null) 2>/dev/null
BEFORE_PID=$(pidof clash 2>/dev/null | tr ' ' '\n' | head -1)
echo "backup size=$(du -sh "$BK" | cut -f1) clash_pid_before=$BEFORE_PID"

cat > "$BK/rollback.sh" <<'RB'
#!/bin/sh
BK_DIR=$(dirname "$0")
echo "=== rollback from $BK_DIR ==="
/etc/init.d/mihomo_bridge stop 2>/dev/null
/etc/init.d/openclash stop 2>/dev/null
[ -f "$BK_DIR/openclash.uci" ] && cp -a "$BK_DIR/openclash.uci" /etc/config/openclash
rm -rf /etc/openclash
cp -a "$BK_DIR/openclash_dir" /etc/openclash
rm -rf /usr/share/openclash
cp -a "$BK_DIR/usr_share_openclash" /usr/share/openclash
rm -rf /www/luci-static/resources/openclash
cp -a "$BK_DIR/www_openclash" /www/luci-static/resources/openclash
cp -a "$BK_DIR/initd_openclash" /etc/init.d/openclash
chmod 0755 /etc/init.d/openclash
[ -f "$BK_DIR/luci_files.tar" ] && tar -xf "$BK_DIR/luci_files.tar" -C /
[ -f "$BK_DIR/mihomo-bridge.old" ] && cp -a "$BK_DIR/mihomo-bridge.old" /usr/bin/mihomo-bridge && chmod 0755 /usr/bin/mihomo-bridge
[ -f "$BK_DIR/mihomo_bridge.uci" ] && cp -a "$BK_DIR/mihomo_bridge.uci" /etc/config/mihomo_bridge
/etc/init.d/openclash start
sleep 3
/etc/init.d/mihomo_bridge start 2>/dev/null
sleep 8
echo "rollback done: clash_pid=$(pidof clash 2>/dev/null) direct=$(curl -s -o /dev/null -w '%{http_code}' --max-time 8 https://www.baidu.com)"
RB
chmod 0755 "$BK/rollback.sh"

echo "=== [3/9] stop mihomo_bridge and OpenClash (network interruption window starts) ==="
/etc/init.d/mihomo_bridge stop 2>/dev/null
/etc/init.d/openclash stop 2>/dev/null
sleep 2
echo "clash_pid_after_stop=$(pidof clash 2>/dev/null || echo none)"

echo "=== [4/9] install clean luci-app-openclash ==="
opkg install --force-reinstall --force-overwrite --force-maintainer "$OC_IPK" 2>&1 | tail -6
if grep -q "mihomo-bridge clean" /etc/init.d/openclash 2>/dev/null; then
    echo "installed via opkg"
else
    echo "opkg path did not install clean files; unpacking data.tar.gz manually"
    TMP=/tmp/oc_clean_unpack
    rm -rf "$TMP"; mkdir -p "$TMP/x" "$TMP/d"
    if tar -xzf "$OC_IPK" -C "$TMP/x" 2>/dev/null && tar -xzf "$TMP/x/data.tar.gz" -C "$TMP/d" 2>/dev/null; then
        cp -a "$TMP/d/." /
        rm -rf "$TMP"
    fi
    if ! grep -q "mihomo-bridge clean" /etc/init.d/openclash 2>/dev/null; then
        echo "clean files still missing; rolling back"
        sh "$BK/rollback.sh"
        exit 1
    fi
fi
chmod 0755 /etc/init.d/openclash

echo "=== [5/9] restore protected runtime data ==="
cp -a "$BK/openclash.uci" /etc/config/openclash
if [ ! -f /etc/openclash/core/clash_meta ]; then
    echo "core missing after install; restoring /etc/openclash from backup"
    rm -rf /etc/openclash
    cp -a "$BK/openclash_dir" /etc/openclash
else
    cp -a "$BK/openclash_dir/." /etc/openclash/
fi
if [ ! -d /usr/share/openclash/ui/metacubexd ]; then
    mkdir -p /usr/share/openclash/ui
    cp -a "$BK/usr_share_openclash/ui/." /usr/share/openclash/ui/ 2>/dev/null
fi
echo "config restored; override_script=$(wc -c < /etc/openclash/custom/openclash_custom_overwrite.sh) bytes"

echo "=== [6/9] upgrade mihomo-bridge binary ==="
cp -a "$MB_BIN" /usr/bin/mihomo-bridge
chmod 0755 /usr/bin/mihomo-bridge
echo "bridge binary md5=$(md5sum /usr/bin/mihomo-bridge | cut -d' ' -f1)"

echo "=== [7/9] start OpenClash ==="
/etc/init.d/openclash start
i=0
while [ "$i" -lt 60 ]; do
    [ -n "$(pidof clash 2>/dev/null)" ] && break
    sleep 1; i=$((i + 1))
done
sleep 3
NEW_PID=$(pidof clash 2>/dev/null)
echo "clash_pid_after_start=${NEW_PID:-NONE}"
if [ -z "$NEW_PID" ]; then
    echo "OpenClash failed to start, rolling back"
    sh "$BK/rollback.sh"
    exit 1
fi

echo "=== [8/9] start mihomo-bridge and trigger update ==="
/etc/init.d/mihomo_bridge start 2>/dev/null
sleep 3
mkdir -p /var/run/mihomo_bridge
date +%s%N > /var/run/mihomo_bridge/trigger
i=0; OK=0
while [ "$i" -lt 45 ]; do
    sleep 2; i=$((i + 1))
    if grep -qE '"stage"[[:space:]]*:[[:space:]]*"(done|unchanged)"' /var/run/mihomo_bridge/status.json 2>/dev/null; then
        OK=1; break
    fi
done
if [ "$OK" -ne 1 ]; then
    echo "bridge run not completed yet; retrigger and wait"
    date +%s%N > /var/run/mihomo_bridge/trigger
    sleep 15
fi

echo "=== [9/9] verification ==="
echo "opkg_version: $(opkg list-installed | grep openclash)"
echo "clean_markers: $(grep -c 'mihomo-bridge clean' /etc/init.d/openclash)"
echo "cron_openclash_count: $(grep -c openclash /etc/crontabs/root 2>/dev/null || echo 0)"
echo "cron_tasks:"; grep openclash /etc/crontabs/root 2>/dev/null | sed 's/^/  /'
echo "clash_pid: $(pidof clash 2>/dev/null)"
echo "bridge_pid: $(pidof mihomo-bridge 2>/dev/null)"
echo "status:"
grep -E '"runId"|"success"|"stage"|"reloadStatus"|"kernelPid"|"error"' /var/run/mihomo_bridge/status.json 2>/dev/null | head -12
echo "direct_http: $(curl -s -o /dev/null -w '%{http_code}' --max-time 10 https://www.baidu.com)"
SECRET=$(uci -q get openclash.config.dashboard_password)
echo "core_delay: $(curl -s -H "Authorization: Bearer $SECRET" --max-time 10 'http://127.0.0.1:9090/proxies/DIRECT/delay?timeout=5000&url=https://www.baidu.com/')"
echo "target_file: $(ls -la /etc/openclash/nano_nachoneko.yaml 2>/dev/null)"
for p in 'tcp-concurrent: true' 'sniffer:' 'GEOSITE,cn,DIRECT' 'DOMAIN-SUFFIX,microsoft.com,nanoPort' 'interval: 300' 'enhanced-mode: fake-ip'; do
    echo "  yaml[$p]=$(grep -cF "$p" /etc/openclash/nano_nachoneko.yaml 2>/dev/null)"
done
echo "dashboard_ui: $(ls /usr/share/openclash/ui 2>/dev/null | head -3 | tr '\n' ' ')"
echo "backup: $BK"
echo "=== bridge log tail ==="
logread | grep -i mihomo-bridge | tail -8
