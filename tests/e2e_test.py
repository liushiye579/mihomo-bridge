#!/usr/bin/env python3
"""Local end-to-end test of the arm64 musl AOT binary via qemu-user-static."""
import json
import os
import shutil
import subprocess
import sys
import time
import urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BIN = sys.argv[1] if len(sys.argv) > 1 else os.path.join(ROOT, "build/out/mihomo-bridge")
PORT = 19091
BASE = f"http://127.0.0.1:{PORT}"
QEMU_MODE = os.environ.get("E2E_QEMU") == "1"
SYSROOT = "/opt/aarch64-linux-musl-cross/aarch64-linux-musl"
TEST_ROOT = os.path.join(SYSROOT, "tmp/mb_test") if QEMU_MODE else "/tmp/mb_test"
UCI_DIR = os.path.join(TEST_ROOT, "uci")
STATUS_DIR = os.path.join(TEST_ROOT, "status")
TARGET_DIR = os.path.join(TEST_ROOT, "openclash")
STATUS_FILE = os.path.join(STATUS_DIR, "status.json")
TRIGGER_FILE = os.path.join(STATUS_DIR, "trigger")

passed = 0
failed = 0


def check(name, condition, detail=""):
    global passed, failed
    if condition:
        passed += 1
        print(f"[PASS] {name}")
    else:
        failed += 1
        print(f"[FAIL] {name}: {detail}")


def control(data):
    req = urllib.request.Request(
        BASE + "/control",
        data=json.dumps(data).encode("utf-8"),
        headers={"Content-Type": "application/json"},
        method="PUT",
    )
    with urllib.request.urlopen(req, timeout=5) as r:
        return json.loads(r.read().decode("utf-8"))


def mock_state():
    with urllib.request.urlopen(BASE + "/state", timeout=5) as r:
        return json.loads(r.read().decode("utf-8"))


def read_status():
    for _ in range(80):
        try:
            with open(STATUS_FILE, "r", encoding="utf-8") as f:
                return json.load(f)
        except (OSError, json.JSONDecodeError):
            time.sleep(0.25)
    raise RuntimeError("status file never appeared")


def wait_run_after(prev_run_id, timeout=20):
    end = time.time() + timeout
    while time.time() < end:
        st = read_status()
        if st.get("runId") and st["runId"] != prev_run_id:
            return st
        time.sleep(0.2)
    raise RuntimeError(f"no new run after {prev_run_id}; last={read_status()}")


def trigger():
    with open(TRIGGER_FILE, "w", encoding="utf-8") as f:
        f.write(str(time.time_ns()))


def rewrite_uci(filename, old, new):
    p = os.path.join(UCI_DIR, filename)
    text = open(p, "r", encoding="utf-8").read()
    assert old in text, f"not found in {filename}: {old}"
    open(p, "w", encoding="utf-8").write(text.replace(old, new, 1))


def main():
    shutil.rmtree(TEST_ROOT, ignore_errors=True)
    for d in (UCI_DIR, STATUS_DIR, TARGET_DIR):
        os.makedirs(d, exist_ok=True)
    shutil.copy(os.path.join(ROOT, "tests/fixtures/mihomo_bridge.uci"), UCI_DIR)
    shutil.copy(os.path.join(ROOT, "tests/fixtures/openclash.uci"), UCI_DIR)
    open(os.path.join(TARGET_DIR, "GeoSite.dat"), "wb").close()

    mock = subprocess.Popen(
        [sys.executable, os.path.join(ROOT, "tests/mock_server.py"), str(PORT),
         os.path.join(ROOT, "tests/fixtures/subscription.yaml")],
        stdout=subprocess.DEVNULL, stderr=subprocess.PIPE, text=True,
    )
    for _ in range(50):
        try:
            mock_state()
            break
        except Exception:
            time.sleep(0.1)
    else:
        raise RuntimeError("mock server failed to start: " + (mock.stderr.read() if mock.stderr else ""))
    env = os.environ.copy()
    env.update({
        "MIHOMO_BRIDGE_UCI_DIR": UCI_DIR,
        "MIHOMO_BRIDGE_STATE_DIR": STATUS_DIR,
        "MIHOMO_BRIDGE_TRIGGER_FILE": TRIGGER_FILE,
        "MIHOMO_BRIDGE_GEOSITE_PATH": os.path.join(TARGET_DIR, "GeoSite.dat"),
        "MIHOMO_BRIDGE_NO_VALIDATE": "1",
    })
    run_cmd = (["qemu-aarch64-static", "-L", SYSROOT, BIN] if QEMU_MODE else [BIN])
    bridge = subprocess.Popen(
        run_cmd, env=env,
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
    )
    try:
        st = read_status()
        for _ in range(60):
            if st.get("runId"):
                break
            time.sleep(0.2)
            st = read_status()

        target = os.path.join(TARGET_DIR, "test_sub.yaml")
        check("first run success", st.get("success") is True and st.get("stage") == "done", str(st))
        check("reload status 204", st.get("reloadStatus") == 204, str(st.get("reloadMessage")))
        check("interval configurable (30)", st.get("intervalMinutes") == 30, str(st.get("intervalMinutes")))

        yaml_text = open(target, "r", encoding="utf-8").read() if os.path.exists(target) else ""
        check("tcp-concurrent injected", "tcp-concurrent: true" in yaml_text)
        check("sniffer enabled", "sniffer:" in yaml_text and "enable: true" in yaml_text)
        check("Microsoft rules rewritten", "DOMAIN-SUFFIX,microsoft.com,nanoPort" in yaml_text and
              "DOMAIN-SUFFIX,microsoft.com,DIRECT" not in yaml_text)
        check("hand-written DOMAIN DIRECT dropped", "DOMAIN,qoder.sh,DIRECT" not in yaml_text)
        check("whitelist DIRECT kept", "DOMAIN-SUFFIX,sub.example.com,DIRECT" in yaml_text and
              "DOMAIN-SUFFIX,cn,DIRECT" in yaml_text)
        check("GEOSITE,cn,DIRECT inserted once", yaml_text.count("GEOSITE,cn,DIRECT") == 1,
              str(yaml_text.count("GEOSITE,cn,DIRECT")))
        check("sniffer extras cleared", "skip-domain" not in yaml_text and "QUIC" not in yaml_text)
        check("dns.fallback removed", "fallback:" not in yaml_text)
        check("url-test interval/tolerance set", "interval: 300" in yaml_text and "tolerance: 100" in yaml_text)
        check("fake-ip mode", "enhanced-mode: fake-ip" in yaml_text)
        check("reload body path matches target",
              json.loads(mock_state()["last_reload"]["body"])["path"] == target,
              str(mock_state()["last_reload"]))

        # Change UCI interval and trigger a manual run
        prev = st["runId"]
        rewrite_uci("mihomo_bridge.uci", "option interval_minutes '30'", "option interval_minutes '5'")
        trigger()
        st = wait_run_after(prev)
        check("interval change picked up", st.get("intervalMinutes") == 5, str(st.get("intervalMinutes")))
        check("manual trigger succeeds", st.get("success") is True and st.get("reloadStatus") == 204, str(st))

        # Simulate OpenClash rebuilding the final config (external rewrite of the target file)
        prev = st["runId"]
        with open(target, "w", encoding="utf-8") as f:
            f.write("external: rebuilt\n"
                    "sniffer:\n"
                    "  enable: false\n"
                    "  skip-domain: ['+.example.com']\n"
                    "  sniff:\n"
                    "    QUIC:\n"
                    "      ports: [443]\n"
                    "rules:\n"
                    "  - MATCH,DIRECT\n")
        trigger()
        st = wait_run_after(prev)
        yaml_text = open(target, "r", encoding="utf-8").read()
        check("external target rewrite triggers re-inject",
              st.get("success") is True and st.get("reloadStatus") == 204 and
              "tcp-concurrent: true" in yaml_text, str(st))
        check("stale sniffer extras replaced",
              "skip-domain" not in yaml_text and "QUIC" not in yaml_text and
              "force-dns-mapping: true" in yaml_text)

        # Pre-existing GEOSITE,cn,DIRECT must not be inserted twice
        prev = st["runId"]
        original_sub = mock_state()["sub_body"]
        control({"sub_body": original_sub.replace(
            "rules:\n", "rules:\n  - GEOSITE,cn,DIRECT\n", 1)})
        trigger()
        st = wait_run_after(prev)
        yaml_text = open(target, "r", encoding="utf-8").read()
        check("pre-existing GEOSITE not duplicated",
              st.get("success") is True and yaml_text.count("GEOSITE,cn,DIRECT") == 1,
              str(yaml_text.count("GEOSITE,cn,DIRECT")))
        control({"sub_body": original_sub})

        # DNS mode switch to redir-host
        prev = st["runId"]
        rewrite_uci("mihomo_bridge.uci", "option dns_mode 'fake-ip'", "option dns_mode 'redir-host'")
        rewrite_uci("mihomo_bridge.uci", "option enhanced_mode 'fake-ip'", "option enhanced_mode 'redir-host'")
        trigger()
        st = wait_run_after(prev)
        yaml_text = open(target, "r", encoding="utf-8").read()
        check("redir-host switch success", st.get("success") is True, str(st))
        check("enhanced-mode redir-host", "enhanced-mode: redir-host" in yaml_text)
        check("fake-ip fields removed", "fake-ip-range" not in yaml_text and "fake-ip-filter" not in yaml_text)
        check("198.18 REJECT removed", "198.18.0.1/16,REJECT" not in yaml_text)
        check("sniffer forced in redir-host", "sniffer:" in yaml_text and "enable: true" in yaml_text)

        # Hot reload transient failure (503) is retried and succeeds
        prev = st["runId"]
        before_retry = mock_state()["reload_count"]
        control({"reload_status": 204, "reload_sequence": [503]})
        trigger()
        st = wait_run_after(prev)
        yaml_text = open(target, "r", encoding="utf-8").read()
        check("reload transient 503 retried",
              st.get("success") is True and st.get("reloadStatus") == 204 and
              mock_state()["reload_count"] >= before_retry + 2,
              f"{st.get('reloadStatus')} count={mock_state()['reload_count'] - before_retry}")

        # Hot reload failure -> rollback
        prev = st["runId"]
        before = yaml_text
        control({"reload_status": 400})
        trigger()
        st = wait_run_after(prev)
        after = open(target, "r", encoding="utf-8").read()
        check("reload 400 reported", st.get("reloadStatus") == 400 and st.get("success") is False, str(st))
        check("target rolled back on reload failure", after == before)

        # Subscription failure -> unchanged target, service alive
        prev = st["runId"]
        control({"reload_status": 204, "sub_status": 500})
        trigger()
        st = wait_run_after(prev)
        after = open(target, "r", encoding="utf-8").read()
        check("subscription 500 reported", st.get("subscriptionHttpCode") == 500 and st.get("success") is False, str(st))
        check("target unchanged on subscription failure", after == before)
        check("service still running", bridge.poll() is None)

        # Dynamic target name from UCI config_path
        prev = st["runId"]
        control({"sub_status": 200})
        rewrite_uci("openclash.uci", "test_sub.yaml", "renamed_sub.yaml")
        trigger()
        st = wait_run_after(prev)
        new_target = os.path.join(TARGET_DIR, "renamed_sub.yaml")
        check("dynamic target path written", os.path.exists(new_target), new_target)
        check("reload path follows new name",
              json.loads(mock_state()["last_reload"]["body"])["path"] == new_target,
              str(mock_state()["last_reload"]))

        print(f"\nsummary: {passed} passed, {failed} failed")
        return 1 if failed else 0
    finally:
        bridge.terminate()
        try:
            out, _ = bridge.communicate(timeout=5)
        except subprocess.TimeoutExpired:
            bridge.kill()
            out, _ = bridge.communicate()
        if out:
            print("=== bridge output ===")
            print(out[:6000])
        mock.terminate()
        mock.wait(timeout=5)


if __name__ == "__main__":
    sys.exit(main())
