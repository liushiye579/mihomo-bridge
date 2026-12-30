#!/bin/sh
# One-off: add rule_op making the subscription domain go through the proxy,
# upgrade the bridge binary and verify one run.
uci -q delete mihomo_bridge.@rule_op[-1] 2>/dev/null
uci add mihomo_bridge rule_op
uci set mihomo_bridge.@rule_op[-1].order=5
uci set mihomo_bridge.@rule_op[-1].action=replace
uci set mihomo_bridge.@rule_op[-1].match='^DOMAIN,nano\.nachoneko\.cn,DIRECT$'
uci set mihomo_bridge.@rule_op[-1].value='DOMAIN,nano.nachoneko.cn,nanoPort'
uci commit mihomo_bridge
echo "=== new rule_op ==="
uci show mihomo_bridge | grep rule_op | head -8
/etc/init.d/mihomo_bridge stop
cp -a /tmp/oc_clean/mihomo-bridge /usr/bin/mihomo-bridge
chmod 0755 /usr/bin/mihomo-bridge
echo "binary md5=$(md5sum /usr/bin/mihomo-bridge | cut -d' ' -f1)"
/etc/init.d/mihomo_bridge start
sleep 3
mkdir -p /var/run/mihomo_bridge
date +%s > /var/run/mihomo_bridge/trigger
i=0
while [ "$i" -lt 40 ]; do
  sleep 2
  i=$((i+1))
  grep -qE '"stage": "(done|unchanged)"' /var/run/mihomo_bridge/status.json 2>/dev/null && break
done
echo "=== status ==="
grep -E '"runId"|"timestamp"|"success"|"stage"|"reloadStatus"|"reloadMessage"|"kernelPid"|"nextRunSeconds"|"consecutiveFailures"|"error"' /var/run/mihomo_bridge/status.json | head -14
echo "=== fingerprint file ==="
cat /var/run/mihomo_bridge/last_fingerprint
echo "=== log ==="
logread | grep mihomo-bridge | tail -8
echo "=== network ==="
echo "direct=$(curl -s -o /dev/null -w '%{http_code}' --max-time 8 https://www.baidu.com)"
echo "pid=$(pidof clash) bridge=$(pidof mihomo-bridge)"
echo "=== rule check in target ==="
grep -n "nano.nachoneko.cn" /etc/openclash/nano_nachoneko.yaml | head -3
echo "=== yaml injected checks ==="
for p in 'tcp-concurrent: true' 'GEOSITE,cn,DIRECT' 'DOMAIN-SUFFIX,microsoft.com,nanoPort' 'interval: 300'; do
  echo "  [$p]=$(grep -cF "$p" /etc/openclash/nano_nachoneko.yaml)"
done
