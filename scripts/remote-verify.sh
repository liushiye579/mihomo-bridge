#!/bin/sh
# Final verification after clean OpenClash deployment.
mkdir -p /root/openclash-clean-pkg
cp -a /tmp/oc_clean/luci-app-openclash_0.48.002-clean1_all.ipk /root/openclash-clean-pkg/ 2>/dev/null
cp -a /tmp/oc_clean/mihomo-bridge_0.1.0-1_aarch64_cortex-a53.ipk /root/openclash-clean-pkg/ 2>/dev/null || true
cp -a /tmp/oc_clean/mihomo-bridge /root/openclash-clean-pkg/ 2>/dev/null

echo "=== version ==="
opkg list-installed | grep -E "openclash|mihomo-bridge|luci-app-mihomo"
echo "=== source markers ==="
echo "init.d clean markers: $(grep -c 'mihomo-bridge clean' /etc/init.d/openclash)"
echo "watchdog clean markers: $(grep -c 'mihomo-bridge clean' /usr/share/openclash/openclash_watchdog.sh)"
echo "custom overwrite restored bytes: $(wc -c < /etc/openclash/custom/openclash_custom_overwrite.sh)"
echo "opkg clean init.d md5: $(md5sum /etc/init.d/openclash | cut -d' ' -f1)"
echo "=== crontab (no openclash.sh / auto restart) ==="
grep openclash /etc/crontabs/root 2>/dev/null
echo "openclash.sh cron count: $(grep -c 'openclash.sh' /etc/crontabs/root 2>/dev/null || echo 0)"
echo "restart cron count: $(grep -c 'openclash restart' /etc/crontabs/root 2>/dev/null || echo 0)"
echo "=== os uci ==="
uci -q get openclash.config.enable; uci -q get openclash.config.config_path; uci -q get openclash.config.auto_update
echo "=== service ==="
echo "clash_pid=$(pidof clash) bridge_pid=$(pidof mihomo-bridge)"
ls -l /etc/rc.d/*mihomo_bridge* 2>/dev/null
echo "=== bridge status ==="
grep -E '"runId"|"timestamp"|"success"|"stage"|"reloadStatus"|"kernelPid"|"nextRunSeconds"|"intervalMinutes"|"consecutiveFailures"' /var/run/mihomo_bridge/status.json
echo "=== fingerprint lines ==="
wc -l < /var/run/mihomo_bridge/last_fingerprint
echo "=== target yaml checks ==="
grep -n "nano.nachoneko.cn" /etc/openclash/nano_nachoneko.yaml | head -2
for p in 'tcp-concurrent: true' 'sniffer:' 'GEOSITE,cn,DIRECT' 'DOMAIN-SUFFIX,microsoft.com,nanoPort' 'interval: 300' 'tolerance: 100' 'enhanced-mode: fake-ip' 'https://doh.pub/dns-query'; do
    echo "  yaml[$p]=$(grep -cF "$p" /etc/openclash/nano_nachoneko.yaml)"
done
echo "dns.fallback count: $(grep -c '^  fallback:' /etc/openclash/nano_nachoneko.yaml || true)"
echo "=== tun / external-ui preserved ==="
grep -nE '^(tun:|external-ui:|mixed-port:|external-controller:|secret:)' /etc/openclash/nano_nachoneko.yaml | sed 's/secret:.*/secret: <redacted>/'
echo "=== dashboard ui ==="
ls /usr/share/openclash/ui | head -4
echo "=== network ==="
echo "direct=$(curl -s -o /dev/null -w '%{http_code}' --max-time 8 https://www.baidu.com) github=$(curl -s -o /dev/null -w '%{http_code}' --max-time 10 https://github.com)"
echo "=== bridge binary md5 ==="
md5sum /usr/bin/mihomo-bridge
echo "=== backups ==="
ls -dt /root/openclash_clean_backup_* 2>/dev/null | head -3
ls /root/openclash-clean-pkg/
