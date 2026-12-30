#!/bin/sh
# Run on RAX3000M only after explicit user approval.
# Safety: never restarts OpenClash, dnsmasq, firewall or the Mihomo process.
set -e

IPK_DIR="${1:-/tmp/mb_ipk}"
TS=$(date +%Y%m%d_%H%M%S)
BACKUP="/root/mihomo_bridge_backup_$TS"
CFG=$(uci -q get openclash.config.config_path)
NAME=$(basename "$CFG")
TARGET="/etc/openclash/$NAME"
API_PORT=$(uci -q get openclash.config.cn_port)
MIXED_PORT=$(uci -q get openclash.config.mixed_port)
SECRET=$(sed -n "s/^secret: *['\"]\{0,1\}\([^'\"[:space:]]*\).*/\1/p" "$TARGET" | head -1)

hot_reload() {
    file="$1"
    secret="$2"
    if [ -n "$secret" ]; then
        curl -s -o /dev/null -w '%{http_code}' --max-time 10 \
            -X PUT "http://127.0.0.1:${API_PORT}/configs?force=true" \
            -H 'Content-Type: application/json' \
            -H "Authorization: Bearer $secret" \
            -d "{\"path\":\"$file\"}"
    else
        curl -s -o /dev/null -w '%{http_code}' --max-time 10 \
            -X PUT "http://127.0.0.1:${API_PORT}/configs?force=true" \
            -H 'Content-Type: application/json' \
            -d "{\"path\":\"$file\"}"
    fi
}

echo "=== [1/7] backup ==="
mkdir -p "$BACKUP"
cp -a "$TARGET" "$BACKUP/$NAME"
cp -a /etc/openclash/custom/openclash_custom_overwrite.sh "$BACKUP/" 2>/dev/null || true
cp -a /etc/config/openclash "$BACKUP/" 2>/dev/null || true
pidof clash > "$BACKUP/clash.pid" 2>/dev/null || true
BEFORE_PID=$(cat "$BACKUP/clash.pid" 2>/dev/null | awk '{print $1}')
echo "backup: $BACKUP"
echo "target: $TARGET  kernel_pid_before: ${BEFORE_PID:-unknown}"

echo "=== [2/7] verify backup config with real core ==="
cp "$BACKUP/$NAME" "/etc/openclash/.mb_precheck.yaml"
/etc/openclash/core/clash_meta -t -d /etc/openclash -d /usr/share/openclash -f /etc/openclash/.mb_precheck.yaml
rm -f /etc/openclash/.mb_precheck.yaml

echo "=== [3/7] ensure OpenClash subscription auto update is off ==="
AUTO_UPDATE=$(uci -q get openclash.config.auto_update)
echo "auto_update before: $AUTO_UPDATE"
if [ "$AUTO_UPDATE" != "0" ]; then
    uci -q set openclash.config.auto_update=0
    uci -q commit openclash
    echo "auto_update set to 0"
fi

echo "=== [4/7] install packages (no service start yet) ==="
/etc/init.d/mihomo_bridge stop 2>/dev/null || true
opkg remove luci-app-mihomo-bridge mihomo-bridge 2>/dev/null || true
opkg install "$IPK_DIR"/mihomo-bridge_*.ipk "$IPK_DIR"/luci-app-mihomo-bridge_*.ipk

echo "=== [5/7] start mihomo-bridge ==="
OLD_RUN_ID=$(grep -o '"runId": *"[^"]*"' /var/run/mihomo_bridge/status.json 2>/dev/null | head -1 || true)
/etc/init.d/mihomo_bridge enable
/etc/init.d/mihomo_bridge stop 2>/dev/null || true
sleep 1
/etc/init.d/mihomo_bridge start

i=0
STATUS=""
while [ "$i" -lt 60 ]; do
    if [ -f /var/run/mihomo_bridge/status.json ]; then
        STATUS=$(cat /var/run/mihomo_bridge/status.json)
        CUR_RUN_ID=$(echo "$STATUS" | grep -o '"runId": *"[^"]*"' | head -1 || true)
        if [ "$CUR_RUN_ID" != "$OLD_RUN_ID" ]; then
            echo "$STATUS" | grep -q '"stage": *"done"' && break
            echo "$STATUS" | grep -q '"success": *false' && break
        fi
    fi
    sleep 1
    i=$((i + 1))
done
echo "$STATUS"

OK=$(echo "$STATUS" | grep -c '"success": *true' || true)
AFTER_PID=$(pidof clash 2>/dev/null | awk '{print $1}')
DIRECT_PROBE=$(curl -s -o /dev/null -w '%{http_code}' --max-time 8 https://www.baidu.com 2>/dev/null || echo 000)
CORE_DELAY=$(curl -s -H "Authorization: Bearer $SECRET" --max-time 8 \
    "http://127.0.0.1:${API_PORT}/proxies/DIRECT/delay?timeout=5000&url=https://www.baidu.com/" 2>/dev/null || echo "")
echo "kernel_pid_after: ${AFTER_PID:-unknown}  direct_probe: $DIRECT_PROBE  core_direct_delay: $CORE_DELAY"

if [ "$OK" -ne 1 ] || [ "$AFTER_PID" != "$BEFORE_PID" ] || [ "$DIRECT_PROBE" != "200" ] || ! echo "$CORE_DELAY" | grep -q delay; then
    echo "=== SAFETY ROLLBACK: hot-reloading original config, no OpenClash restart ==="
    /etc/init.d/mihomo_bridge stop 2>/dev/null || true
    cp "$BACKUP/$NAME" "$TARGET.bridge.restore" && mv -f "$TARGET.bridge.restore" "$TARGET"
    RC=$(hot_reload "$TARGET" "$SECRET")
    echo "rollback reload status: $RC"
    echo "kernel pid after rollback: $(pidof clash 2>/dev/null || echo unknown)"
    echo "FAILED - inspect backup: $BACKUP"
    exit 1
fi

echo "=== [6/7] verify LuCI ACL and state read ==="
ubus call file read "{\"path\":\"/var/run/mihomo_bridge/status.json\"}" >/dev/null && echo "status readable via ubus: OK" || echo "status readable via ubus: CHECK ACL"

echo "=== [7/7] gray deploy OK ==="
echo "backup: $BACKUP"
echo "rollback: sh $BACKUP/rollback.sh  (or scripts/gray-rollback.sh $BACKUP)"
