'use strict';
'require view';
'require form';
'require uci';
'require rpc';
'require dom';
'require ui';

var writeTrigger = rpc.declare({
	object: 'file',
	method: 'write',
	params: ['path', 'data'],
	expect: {}
});

var TRIGGER_PATH = '/var/run/mihomo_bridge/trigger';

function notifyBridge() {
	return writeTrigger(TRIGGER_PATH, String(Date.now())).catch(function () { });
}

return view.extend({
	load: function () {
		return uci.load('mihomo_bridge');
	},

	handleSave: function () {
		var tasks = Array.prototype.map.call(
			document.getElementById('maincontent').querySelectorAll('.cbi-map'),
			function (map) { return DOM.callClassMethod(map, 'save'); });

		return Promise.all(tasks).then(function () {
			return notifyBridge();
		}).then(function () {
			ui.addNotification(null, E('p', {}, '已保存，并已通知 Mihomo Bridge 立即重新生成配置（通常 3~5 秒生效）。'), 'info');
		});
	},

	render: function () {
		var m, s, o;

		m = new form.Map('mihomo_bridge', 'Mihomo Bridge',
			'Mihomo Bridge 定时拉取 OpenClash 当前订阅，把订阅内容与 UCI 规则/参数合并后热重载 Mihomo 内核，不重启 OpenClash。' +
			'本页的“规则修改”和“参数覆写”在订阅内容之后应用，优先级最高，保存后会自动通知 bridge 立即生效。');

		s = m.section(form.NamedSection, 'global', 'global', '基础设置');

		o = s.option(form.Flag, 'enabled', '启用 Bridge');
		o.rmempty = false;
		o.description = '关闭后 bridge 保持运行但不再拉取订阅或写入配置。';

		o = s.option(form.Value, 'interval_minutes', '订阅轮询间隔（分钟）');
		o.datatype = 'range(1, 1440)';
		o.default = '30';
		o.description = '成功更新后等待多久再拉取下一次；失败时首次 1 分钟后重试，之后按最大退避时间重试。';

		o = s.option(form.ListValue, 'dns_mode', 'DNS 模式（兜底）');
		o.value('fake-ip', 'Fake-IP');
		o.value('redir-host', 'Redir-Host');
		o.default = 'fake-ip';
		o.description = '实际以 OpenClash 的“运行模式”为准（bridge 运行时跟随 OpenClash）；仅当 OpenClash 未配置时使用此项。在 OpenClash 运行状态页切换 DNS 模式会自动同步到这里。';

		o = s.option(form.Value, 'max_backoff_minutes', '失败最大退避（分钟）');
		o.datatype = 'range(1, 1440)';

		s = m.section(form.NamedSection, 'dns', 'dns', 'Redir-Host 模式附加处理');

		o = s.option(form.ListValue, 'enhanced_mode', '生成配置中的 enhanced-mode（兜底）');
		o.value('fake-ip', 'Fake-IP');
		o.value('redir-host', 'Redir-Host');
		o.description = '同“DNS 模式（兜底）”，实际跟随 OpenClash 运行模式。';

		o = s.option(form.Flag, 'remove_fake_ip_fields_in_redir_host', 'Redir-Host 下移除 Fake-IP 字段');
		o.description = '删掉 dns.fake-ip-range / fake-ip-filter 等 Fake-IP 专用字段。';
		o = s.option(form.Flag, 'remove_19818_reject_in_redir_host', 'Redir-Host 下移除 198.18.0.1/16 REJECT 规则');
		o = s.option(form.Flag, 'ensure_sniffer_in_redir_host', 'Redir-Host 下强制开启 sniffer');

		s = m.section(form.TableSection, 'rule_op', '规则修改（rule_op）',
			'在订阅自带的 rules 基础上按“顺序”从小到大依次执行；规则来自订阅原文，因此 OpenClash 对 rules / 代理组 / 节点所做的覆写在 bridge 注入后会被本表取代。');
		s.anonymous = true;
		s.addremove = true;
		s.sortable = false;
		s.nodescriptions = false;
		s.addbtntitle = '添加规则修改';

		o = s.option(form.Value, 'order', '顺序');
		o.datatype = 'uinteger';
		o.default = '100';
		o.description = '数字越小越先执行，例如 5 先于 10、20、30。';

		o = s.option(form.ListValue, 'action', '动作');
		o.value('replace', '替换匹配的行');
		o.value('delete', '删除匹配的行');
		o.value('insert', '插入到规则最顶部');
		o.value('insert_before', '插入到匹配行之前');
		o.value('insert_before_if_absent', '插入到匹配行之前（已存在则跳过）');
		o.value('append', '追加到规则最底部');

		o = s.option(form.Value, 'match', '匹配正则');
		o.description = '对整条规则行（不含前导 "- "）做正则匹配，例如 ^DOMAIN-SUFFIX,microsoft\\.com,DIRECT$';

		o = s.option(form.Value, 'except', '排除正则');
		o.description = '可选，仅用于 delete：匹配且不命中排除正则的行才会被删除。';

		o = s.option(form.Value, 'value', '规则行');
		o.description = '替换/插入/追加使用的完整规则，例如 DOMAIN,sub.example.com,nanoPort';

		o = s.option(form.Value, 'condition', '执行条件');
		o.description = '可选，例如 geosite_dat_exists（仅当 /etc/openclash/GeoSite.dat 存在时执行）。';

		s = m.section(form.TableSection, 'param', '参数覆写（param）',
			'按 YAML 路径修改最终配置的其它字段，在所有规则修改与 DNS 模式处理之前应用；与 OpenClash 同名设置冲突时以这里为准。');
		s.anonymous = true;
		s.addremove = true;
		s.sortable = false;
		s.nodescriptions = false;
		s.addbtntitle = '添加参数覆写';

		o = s.option(form.Value, 'name', '名称');
		o.description = '仅用于备注/状态页展示，例如 sniffer_enable。';

		o = s.option(form.Value, 'path', 'YAML 路径');
		o.description = '点分路径，如 tcp-concurrent、dns.nameserver、sniffer.sniff.TLS.ports，也支持过滤写法 proxy-groups[type=url-test].interval';

		o = s.option(form.ListValue, 'action', '动作');
		o.value('set', '设置');
		o.value('delete', '删除');
		o.value('merge_list', '合并列表');

		o = s.option(form.ListValue, 'type', '值类型');
		o.value('bool', '布尔');
		o.value('int', '整数');
		o.value('string', '字符串');
		o.value('string_list', '字符串列表');
		o.value('int_list', '整数列表');

		o = s.option(form.Value, 'value', '值');
		o.description = '列表类型用英文逗号分隔，例如 443,8443。';

		this.map = m;

		/*
		 * The parameter / rule tables carry up to seven columns. Left to the
		 * theme's intrinsic table width they grow wider than the card and the
		 * right-hand columns (type, value, row actions) get clipped, so pin the
		 * tables to the card width with fixed column proportions and let the
		 * inputs shrink inside their cells.
		 */
		var style = document.getElementById('mb-config-table-style');
		if (!style) {
			style = document.createElement('style');
			style.id = 'mb-config-table-style';
			style.textContent = [
				'#cbi-mihomo_bridge-param, #cbi-mihomo_bridge-rule_op { display: block !important; overflow-x: visible !important; }',
				'#cbi-mihomo_bridge-param > table.table, #cbi-mihomo_bridge-rule_op > table.table { table-layout: fixed !important; width: 100% !important; min-width: 0 !important; margin-left: 0 !important; margin-right: 0 !important; }',
				'#cbi-mihomo_bridge-param > table.table .td, #cbi-mihomo_bridge-param > table.table .th, #cbi-mihomo_bridge-rule_op > table.table .td, #cbi-mihomo_bridge-rule_op > table.table .th { min-width: 0 !important; white-space: normal !important; overflow-wrap: anywhere; padding-left: .5rem !important; padding-right: .5rem !important; }',
				'#cbi-mihomo_bridge-param > table.table .td input[type="text"], #cbi-mihomo_bridge-param > table.table .td select, #cbi-mihomo_bridge-rule_op > table.table .td input[type="text"], #cbi-mihomo_bridge-rule_op > table.table .td select { width: 100% !important; max-width: 100% !important; min-width: 0 !important; box-sizing: border-box; }',
				'#cbi-mihomo_bridge-param table.table tr > :nth-child(1) { width: 15%; }',
				'#cbi-mihomo_bridge-param table.table tr > :nth-child(2) { width: 26%; }',
				'#cbi-mihomo_bridge-param table.table tr > :nth-child(3) { width: 12%; }',
				'#cbi-mihomo_bridge-param table.table tr > :nth-child(4) { width: 11%; }',
				'#cbi-mihomo_bridge-param table.table tr > :nth-child(5) { width: 22%; }',
				'#cbi-mihomo_bridge-param table.table tr > :nth-child(6) { width: 14%; }',
				'#cbi-mihomo_bridge-rule_op table.table tr > :nth-child(1) { width: 7%; }',
				'#cbi-mihomo_bridge-rule_op table.table tr > :nth-child(2) { width: 18%; }',
				'#cbi-mihomo_bridge-rule_op table.table tr > :nth-child(3) { width: 23%; }',
				'#cbi-mihomo_bridge-rule_op table.table tr > :nth-child(4) { width: 13%; }',
				'#cbi-mihomo_bridge-rule_op table.table tr > :nth-child(5) { width: 17%; }',
				'#cbi-mihomo_bridge-rule_op table.table tr > :nth-child(6) { width: 10%; }',
				'#cbi-mihomo_bridge-rule_op table.table tr > :nth-child(7) { width: 12%; }'
			].join('\n');
			document.head.appendChild(style);
		}

		return m.render();
	}
});
