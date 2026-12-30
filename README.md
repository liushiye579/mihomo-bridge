# Mihomo Bridge

给 OpenClash 用的一个小插件：**订阅更新自动生效、不断网**，规则改动从"写脚本"变成"填表格"。

> 一句话原理：后台常驻一个小程序，定时去取订阅；内容没变就跳过，有新内容就生成新配置、先让内核检查一遍，再让内核原地换上新配置（热重载），全程不重启 OpenClash。

## 它解决什么问题

原来在 OpenWrt 上用 OpenClash，通常要靠一个"覆写脚本"在启动时改配置，会遇到几件烦人的事：

1. **改一条规则要重启 OpenClash**，重启期间网络会断几秒；订阅更新后规则也不一定跟着生效。
2. **订阅自带规则把一些常用站点分到"直连"**，结果打开慢、有时要刷新第二次、Qoder 这类工具会反复提示网络重试。
3. **重启 OpenClash 后脚本被冲掉、要再等一轮**，刚开机的前几十秒不稳定。
4. **脚本里的规则写死在文件里**，换订阅、改想法都得 ssh 上去改文件。

Mihomo Bridge 把这件事拆开了：订阅拉取、规则注入、热重载由这个独立的小程序负责；OpenClash 只管启动内核。规则存在 UCI 配置文件里，在网页上就能改。

## 包里有什么

每个压缩包都同时给了 **IPK**（给用 `opkg` 的系统，例如 Kwrt 25.12）和 **APK**（给已经换成 `apk` 软件管理的新版 OpenWrt，如官方 25.12）两种格式，按你的系统二选一，内容一样。

| 包 | IPK（opkg） | APK（apk） | 作用 |
|---|---|---|---|
| 后台程序 | `mihomo-bridge_0.1.1-1_aarch64_cortex-a53.ipk` | `mihomo-bridge-0.1.1-r1.apk` | 真正干活的常驻小程序（arm64 设备） |
| 网页管理页 | `luci-app-mihomo-bridge_0.1.1-1_all.ipk` | `luci-app-mihomo-bridge-0.1.1-r1.apk` | 在 LuCI 里改规则、看状态、点"立即更新" |
| OpenClash 干净版 | `luci-app-openclash_0.48.002-clean1_all.ipk` | `luci-app-openclash-0.48.002a-r1.apk` | 基于上游 0.48.002 的最小改动版：关掉它自己的订阅自动更新/自动重启/覆写脚本执行，启动后通知后台程序补回规则 |

文件都在 [`dist/`](dist) 目录，也可以从本仓库的 Releases 页面下载。

> APK 版本号里的 `0.48.002a` 就是 IPK 里 `0.48.002-clean1` 的意思——`apk` 的版本号不允许带 `-clean1` 这种写法，只好换个写法表达"基于 0.48.002 的修改版"。

## 安装前确认

- 路由器是 **arm64（aarch64）**，已经装好 **OpenClash 0.48.002**（`opkg list-installed | grep openclash` 可以看到版本）。
- 有 SSH 权限，能往路由器传文件。
- 建议先把原配置备份一份：

```sh
cp -a /etc/config/openclash /root/openclash.uci.bak
cp -a /etc/openclash /root/openclash.bak
```

## 安装

### 用 IPK 的系统（opkg，例如 Kwrt）

```sh
# 1) 把三个 .ipk 传到路由器 /tmp
scp dist/*.ipk root@192.168.0.1:/tmp/

# 2) 登录路由器
ssh root@192.168.0.1

# 3) 先装后台程序和管理页
opkg install /tmp/mihomo-bridge_0.1.1-1_aarch64_cortex-a53.ipk /tmp/luci-app-mihomo-bridge_0.1.1-1_all.ipk

# 4) 用干净版替换 OpenClash（这一步会重启一次 OpenClash，网络断几秒，属正常）
opkg install --force-reinstall /tmp/luci-app-openclash_0.48.002-clean1_all.ipk
/etc/init.d/openclash restart
```

装完后等约 10 秒，刷新浏览器，进入 **服务 → Mihomo Bridge** 就能看到状态。

### 用 APK 的系统（apk，官方 OpenWrt 25.12 等）

```sh
scp dist/*.apk root@192.168.0.1:/tmp/
ssh root@192.168.0.1

apk add --allow-untrusted /tmp/mihomo-bridge-0.1.1-r1.apk \
                       /tmp/luci-app-mihomo-bridge-0.1.1-r1.apk
apk add --allow-untrusted /tmp/luci-app-openclash-0.48.002a-r1.apk
/etc/init.d/openclash restart
```

说明：这些 APK 没有用 OpenWrt 官方签名，所以要加 `--allow-untrusted`（允许本地未签名包）。APK 和 IPK 用同一份源码和文件清单生成，也通过了 `apk` 工具的校验，但**目前的实测环境是 opkg 的 Kwrt，APK 还没有在 apk 系统真机上跑过**，如果遇到问题欢迎反馈。

## 装完怎么用

### 界面在哪

- **服务 → Mihomo Bridge**：设置、状态、规则表。
- OpenClash 的「运行状态」页：版本区会多一个 **Mihomo Bridge** 版本标记，右上角也有快捷入口。

### 它会做什么

- **定时检查订阅**：默认 30 分钟一次，可以在页面里改（改完下一轮就生效，不用重启）。
- **没变化就不动**：订阅内容、你的规则设置、目标文件都没变的话直接跳过，不会白折腾一次重载。
- **有变化才更新**：取订阅 → 和当前配置合并 → 让内核检查新配置是否合法 → 备份旧文件 → 写入新文件 → 热重载。任何一步失败都会保留/还原旧配置。
- **失败会自己回滚**：热重载被内核拒绝时，自动把备份的旧文件放回去，状态页会写明原因；下一轮自动重试。

### 改规则

打开 **Mihomo Bridge** 页面，有两张表：

- **规则操作（rule_op）**：对规则列表做替换、删除、插入、追加。每行是一条规则文本，例如 `DOMAIN-SUFFIX,microsoft.com,nanoPort`；`match` 是"要找哪一行"的正则，`value` 是"换成什么/插入什么"。
- **参数覆盖（param）**：改 YAML 里某个字段的值，比如 DNS、sniffer、并发拨号、测速间隔等，按点号路径（如 `dns.nameserver`）指定。

保存后 3～5 秒内生效。页面里每项都带中文说明。

> 默认配置里的 `sub.example.com` 和 `nanoPort` 是示例值：来自作者自己的订阅域名和代理组名。**请按你自己的订阅实际内容改**，否则那几条规则不会命中任何东西（也不会出错）。

### 和 OpenClash 自带设置的关系（重要）

- 后台程序会把订阅原文里的**节点、代理组、规则**这几个部分套到当前配置上，再叠加上面两张表里的设置。
- 所以 OpenClash 插件里的「覆写设置 / 自定义规则」对**规则、节点、代理组**不再起作用；请统一改到 Mihomo Bridge 页面。
- 而 TUN、端口、DNS 基础配置、外置面板这些"非订阅内容"会保留 OpenClash 的设置。
- DNS 模式（Fake-IP / Redir-Host）跟随 OpenClash，状态页的切换按钮会同步两边。

## 常见问题

**会断网吗？**
正常定时更新不断网（热重载不重启内核）。装/重启 OpenClash 时本身会断几秒，这是 OpenClash 的行为；重启后约 8～10 秒内后台程序会自动把规则补回去。

**更新失败会怎样？**
有三层保护：写之前先用内核检查新配置（不合格就不写）；写入前备份旧文件为 `xxx.yaml.bridge.prev`；热重载被拒绝时自动还原。运行中的网络不受影响，状态页能看到失败原因。

**内核升级了会不会把配置弄坏？**
检查新配置用的就是当前内核本身。新内核不认旧配置时，这一步直接不通过、什么也不动；写入后重载失败也会回滚。如果新内核连启动都不行，那属于内核包问题，需要用 `opkg` 降级内核或恢复备份。

**系统升级后还在吗？**
配置在 `/etc/config/mihomo_bridge`，已列入升级保留清单；但系统重刷后软件包需要重装一次（重新装这三个包即可），配置会自动接上。

**怎么卸载 / 还原？**

```sh
# 卸掉插件（后台程序和页面）
opkg remove mihomo-bridge luci-app-mihomo-bridge      # apk 系统用 apk del
# 还原原版 OpenClash：装回官方源里的版本即可，配置不受影响
opkg update && opkg install --force-reinstall luci-app-openclash
```

**支持别的路由器 / 架构吗？**
目前只提供了 arm64（aarch64）的二进制包。其它架构需要自己编译（见下方"从源码构建"）。

## 从源码构建

仓库结构：

| 目录 | 内容 |
|---|---|
| `src/MihomoBridge/` | 后台程序（C#，编译成不依赖运行时的原生二进制） |
| `package/` | 两个 OpenWrt 包的文件（配置默认值、启动脚本、网页） |
| `vendor/OpenClash/` | 改过的 OpenClash 源码（上游 0.48.002，提交 `e553e82`），改动见 `patches/openclash-clean.patch` |
| `scripts/` | 构建脚本：`build.sh`（程序 + IPK）、`build-openclash-clean.sh`（OpenClash 干净版）、`build-apk.sh`（APK） |
| `tests/` | 端到端测试和示例数据（`e2e_test.py`，32 项检查） |
| `dist/` | 打好的 IPK / APK 成品 |
| `docs/需求文档.md` | 更详细的设计说明（想看实现细节再看） |

在 Linux 或 WSL（Ubuntu）里：

```sh
bash scripts/build.sh                    # 编译后台程序并打出两个 IPK
bash scripts/build-openclash-clean.sh    # 打出 OpenClash 干净版 IPK（顺带更新 patches/ 下的补丁）
APK=/opt/apktools/sbin/apk.static bash scripts/build-apk.sh   # 打出三个 APK
python3 tests/e2e_test.py build/test-x64/mihomo-bridge        # 跑测试（x64 测试版需另编）
```

依赖：.NET 11 SDK、aarch64 musl 交叉工具链（`scripts/build.sh` 里写了期望路径，可按需修改）、`apk` 工具（可用 Alpine 的 `apk-tools-static` 里的 `apk.static`）。这些命令都是给我们自己的环境写的，路径不同时改脚本顶部的变量即可。

## 已知限制

- 只提供 **aarch64** 架构的二进制；其它架构要自己编译。
- **APK 包未在 apk 系统真机上实测**，只在工具层验证了格式和文件清单。
- 干净版 OpenClash 基于上游 **0.48.002** 修改；其它版本可能需要重新打补丁。
- 后台程序会以订阅原文覆盖规则/节点/代理组，OpenClash 插件内的对应自定义项不生效（统一在 Mihomo Bridge 页面改）。
- 默认规则是作者自用配置的通用化示例，装好请按自己的订阅调整。

## 许可证

本项目采用 **MIT 许可证**，见 [LICENSE](LICENSE)。

其中：

- `vendor/OpenClash/` 是 [vernesong/OpenClash](https://github.com/vernesong/OpenClash) 的修改版，遵循其 **MIT** 许可证（见 `vendor/OpenClash/LICENSE`）。
- Mihomo 内核（MetaCubeX/mihomo）是 **GPL-3.0**，本仓库不包含内核程序，安装时由 OpenClash 自行下载。
