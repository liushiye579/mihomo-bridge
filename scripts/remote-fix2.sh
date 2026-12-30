#!/bin/sh
# Restore missing rule_op order 30, break the subscription-direct deadlock by hot-reloading
# the current final config with the subscription domain routed via proxy, then trigger bridge.
set -u
echo "=== [1] restore rule_op order 30 ==="
if ! uci show mihomo_bridge 2>/dev/null | grep -q "order='30'"; then
    uci add mihomo_bridge rule_op >/dev/null
    uci set mihomo_bridge.@rule_op[-1].order=30
    uci set mihomo_bridge.@rule_op[-1].action=insert_before
    uci set mihomo_bridge.@rule_op[-1].match='^GEOIP,CN,DIRECT$'
    uci set mihomo_bridge.@rule_op[-1].value='GEOSITE,cn,DIRECT'
    uci set mihomo_bridge.@rule_op[-1].condition='geosite_dat_exists'
    uci commit mihomo_bridge
    echo "restored order 30"
else
    echo "order 30 already present"
fi
uci show mihomo_bridge | grep -E "@rule_op\[[0-9]+\]\.order" | sed 's/^/  /'

echo "=== [2] patch current final config: sub domain -> nanoPort ==="
TARGET=/etc/openclash/nano_nachoneko.yaml
cp -a "$TARGET" /tmp/mb_target_before_rulefix.yaml
sed -i "s/DOMAIN,nano.nachoneko.cn,DIRECT/DOMAIN,nano.nachoneko.cn,nanoPort/; s/DOMAIN,nano\.nachoneko\.cn,DIRECT/DOMAIN,nano.nachoneko.cn,nanoPort/" "$TARGET"
grep -n "nano.nachoneko.cn" "$TARGET" | head -3

echo "=== [3] validate with real core ==="
/etc/openclash/core/clash_meta -t -d /etc/openclash -d /usr/share/openclash -f "$TARGET" 2>&1 | tail -3

echo "=== [4] hot reload ==="
SECRET=$(uci -q get openclash.config.dashboard_password)
RC=$(curl -s -o /dev/null -w '%{http_code}' --max-time 10 -X PUT "http://127.0.0.1:9090/configs?force=true" -H "Content-Type: application/json" -H "Authorization: Bearer $SECRET" -d '{"path":"/etc/openclash/nano_nachoneko.yaml"}')
echo "reload_rc=$RC"
sleep 3
echo "direct=$(curl -s -o /dev/null -w '%{http_code}' --max-time 8 https://www.baidu.com)"
echo "core_delay=$(curl -s -H "Authorization: Bearer $SECRET" --max-time 8 'http://127.0.0.1:9090/proxies/DIRECT/delay?timeout=5000&url=https://www.baidu.com/')"
echo "pid=$(pidof clash)"

echo "=== [5] trigger bridge and wait ==="
mkdir -p /var/run/mihomo_bridge
PREV=$(grep -o '"runId": "[^"]*"' /var/run/mihomo_bridge/status.json 2>/dev/null | head -1 | cut -d'"' -f4)
date +%s > /var/run/mihomo_bridge/trigger
i=0
OK=0
while [ "$i" -lt 45 ]; do
    sleep 2
    i=$((i+1))
    CUR=$(grep -o '"runId": "[^"]*"' /var/run/mihomo_bridge/status.json 2>/dev/null | head -1 | cut -d'"' -f4)
    if [ -n "$CUR" ] && [ "$CUR" != "$PREV" ]; then
        if grep -qE '"stage": "(done|unchanged)"' /var/run/mihomo_bridge/status.json 2>/dev/null; then
            OK=1
            break
        fi
        if grep -qE '"success": false' /var/run/mihomo_bridge/status.json 2>/dev/null; then
            OK=1
            break
        fi
    fi
done
echo "=== status ==="
grep -E '"runId"|"timestamp"|"success"|"stage"|"reloadStatus"|"reloadMessage"|"kernelPid"|"nextRunSeconds"|"consecutiveFailures"|"error"' /var/run/mihomo_bridge/status.json | head -14
echo "=== fingerprint (should be 2 lines) ==="
cat /var/run/mihomo_bridge/last_fingerprint
echo "=== log ==="
logread | grep mihomo-bridge | tail -8
echo "=== network ==="
echo "direct=$(curl -s -o /dev/null -w '%{http_code}' --max-time 8 https://www.baidu.com)"
echo "github=$(curl -s -o /dev/null -w '%{http_code}' --max-time 10 https://github.com)"
echo "pid=$(pidof clash) bridge=$(pidof mihomo-bridge)"
echo "=== target rule ==="
grep -n "nano.nachoneko.cn" /etc/openclash/nano_nachoneko.yaml | head -3
