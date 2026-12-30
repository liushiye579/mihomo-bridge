'use strict';
'require view';
'require ui';
'require rpc';

var readStatus = rpc.declare({
	object: 'file',
	method: 'read',
	params: ['path'],
	expect: { data: '' }
});

var writeTrigger = rpc.declare({
	object: 'file',
	method: 'write',
	params: ['path', 'data'],
	expect: {}
});

var STATUS_PATH = '/var/run/mihomo_bridge/status.json';
var TRIGGER_PATH = '/var/run/mihomo_bridge/trigger';

function kvRow(label, value) {
	return E('tr', {}, [
		E('td', { class: 'w-33' }, label),
		E('td', {}, String(value == null ? '-' : value))
	]);
}

return view.extend({
	render: function () {
		var table = E('table', { class: 'table' });
		var summary = E('div', { class: 'mb-summary' }, [E('em', {}, _('Loading status...'))]);
		var button = E('button', { class: 'btn cbi-button cbi-button-action' }, _('Update now'));
		var lastRunId = null;

		function refresh() {
			return readStatus(STATUS_PATH).then(function (text) {
				var st = JSON.parse(text);
				var success = st.success === true;
				summary.textContent = success
					? _('Last update succeeded (%s)').format(st.timestamp || '-')
					: _('Last update failed (%s): %s').format(st.timestamp || '-', st.error || _('unknown error'));
				summary.className = 'mb-summary ' + (success ? 'mb-ok' : 'mb-fail');

				var rows = [
					kvRow(_('Version'), st.version),
					kvRow(_('Run ID'), st.runId),
					kvRow(_('Stage'), st.stage),
					kvRow(_('Trigger'), st.trigger),
					kvRow(_('DNS mode'), st.dnsMode),
					kvRow(_('Target path'), st.targetPath),
					kvRow(_('Secondary path'), st.secondaryPath),
					kvRow(_('Subscription HTTP'), st.subscriptionHttpCode),
					kvRow(_('Subscription bytes'), st.subscriptionBytes),
					kvRow(_('Reload status'), st.reloadStatus),
					kvRow(_('Reload message'), st.reloadMessage),
					kvRow(_('Validation'), st.validationExecuted ? (st.validationOk ? 'ok' : 'failed') : 'skipped'),
					kvRow(_('Error'), st.error),
					kvRow(_('Interval (min)'), st.intervalMinutes),
					kvRow(_('Next run (s)'), st.nextRunSeconds)
				];
				if (st.warnings && st.warnings.length)
					rows.push(kvRow(_('Warnings'), st.warnings.join(' | ')));
				if (st.injectionSummary && st.injectionSummary.length)
					rows.push(kvRow(_('Injection summary'), st.injectionSummary.join(' | ')));

				table.innerHTML = '';
				rows.forEach(function (r) { table.appendChild(r); });

				if (lastRunId && st.runId !== lastRunId)
					ui.addNotification(null, E('p', {}, success
						? _('Update finished successfully.')
						: _('Update failed: %s').format(st.error || _('unknown error'))),
						success ? 'info' : 'danger');
				lastRunId = st.runId;
			}).catch(function (err) {
				summary.textContent = _('Status unavailable: %s').format(String(err));
				summary.className = 'mb-summary mb-fail';
			});
		}

		button.addEventListener('click', function (ev) {
			ev.preventDefault();
			button.disabled = true;
			writeTrigger(TRIGGER_PATH, String(Date.now())).then(function () {
				ui.addNotification(null, E('p', {}, _('Update requested.')));
				return refresh();
			}).catch(function (err) {
				ui.addNotification(null, E('p', {}, _('Trigger failed: %s').format(String(err))), 'danger');
			}).finally(function () {
				button.disabled = false;
			});
		});

		refresh();
		this._timer = window.setInterval(refresh, 3000);

		return E('div', { class: 'mb-status' }, [
			E('style', {}, '.mb-summary{margin:12px 0;padding:8px 10px;border-radius:4px}.mb-ok{background:var(--success-bg,#e6f4ea)}.mb-fail{background:var(--danger-bg,#fce8e6)}'),
			E('div', { class: 'right', style: 'margin-bottom:8px' }, [button]),
			summary,
			table
		]);
	},

	handleCleanup: function () {
		if (this._timer)
			window.clearInterval(this._timer);
	}
});
