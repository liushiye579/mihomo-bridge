#!/bin/sh
# Restore pre-gray OpenClash state via hot reload; never restarts OpenClash.
set -e

BACKUP="${1:?usage: gray-rollback.sh <backup_dir>}"
CFG=$(uci -q get openclash.config.config_path)
NAME=$(basename "$CFG")
TARGET="/etc/openclash/$NAME"
API_PORT=$(uci -q get openclash.config.cn_port)
SECRET=$(sed -n "s/^secret: *['\"]\{0,1\}\([^'\"[:space:]]*\).*/\1/p" "$BACKUP/$NAME" | head -1)

echo "stopping mihomo-bridge"
/etc/init.d/mihomo_bridge stop 2>/dev/null || true
/etc/init.d/mihomo_bridge disable 2>/dev/null || true
opkg remove luci-app-mihomo-bridge mihomo-bridge 2>/dev/null || true

echo "restoring $TARGET from $BACKUP/$NAME"
cp "$BACKUP/$NAME" "$TARGET.bridge.restore"
mv -f "$TARGET.bridge.restore" "$TARGET"

echo "hot-reloading original config (no OpenClash restart)"
if [ -n "$SECRET" ]; then
    RC=$(curl -s -o /dev/null -w '%{http_code}' --max-time 10 \
        -X PUT "http://127.0.0.1:${API_PORT}/configs?force=true" \
        -H 'Content-Type: application/json' \
        -H "Authorization: Bearer $SECRET" \
        -d "{\"path\":\"$TARGET\"}")
else
    RC=$(curl -s -o /dev/null -w '%{http_code}' --max-time 10 \
        -X PUT "http://127.0.0.1:${API_PORT}/configs?force=true" \
        -H 'Content-Type: application/json' \
        -d "{\"path\":\"$TARGET\"}")
fi
echo "reload status: $RC"

[ -f "$BACKUP/openclash_custom_overwrite.sh" ] && cp -a "$BACKUP/openclash_custom_overwrite.sh" /etc/openclash/custom/
[ -f "$BACKUP/openclash" ] && cp -a "$BACKUP/openclash" /etc/config/openclash
echo "rollback complete; OpenClash and Mihomo PID were not restarted"
