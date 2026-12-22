import { t, type LabelKey } from '../i18n';
import type { Conn, ConnectionCheck, ConnectionEvent, Device, HostToMain, SpatialPlaybackSummary } from '../protocol';

type OutputRoute = Extract<HostToMain, { type: 'outputRoute' }>;
export type ConnectionReading = { check: ConnectionCheck; receivedAt: Date; connection: Conn | null };
type Endpoint = 'playback' | 'callInput' | 'callOutput';

function endpointPresence(check: ConnectionCheck, key: Endpoint): boolean | undefined {
  if (!check.knownEndpoints) return undefined;
  // Older hosts sent only the friendly name, which Windows can omit for an active endpoint.
  const reported = check.endpoints?.[key];
  if (reported !== undefined) return reported;
  if (check[key] || (key === 'callInput' && check.callMuted !== undefined)) return true;
  return undefined;
}

export function endpointLabel(check: ConnectionCheck, key: Endpoint): string {
  const present = endpointPresence(check, key);
  if (present === undefined) return t('diagnostics.unknown');
  if (!present) return t('diagnostics.unavailable');
  const name = check[key] || t('soundWorkspace.unnamedOutput');
  return key === 'callInput' && check.callMuted ? t('diagnostics.mutedInput', { name }) : name;
}

type Finding = {
  tone: 'ready' | 'info' | 'attention';
  title: string;
  detail: string;
  settings?: 'openBluetoothSettings' | 'openSoundSettings';
};

export function connectionFinding({ check, connection }: ConnectionReading): Finding {
  const advice = (tone: Finding['tone'], title: LabelKey, detail: LabelKey, settings?: Finding['settings']): Finding =>
    ({ tone, title: t(title), detail: t(detail), settings });
  switch (check.service) {
    case 'restart': return advice('attention', 'diagnostics.service.restart', 'diagnostics.next.restart');
    case 'appOnly': return advice('info', 'diagnostics.desktopOnly', 'setup.desktopOnly', 'openBluetoothSettings');
    case 'native': return advice('info', 'diagnostics.service.native', 'diagnostics.next.native', 'openBluetoothSettings');
    case 'checking': return advice('info', 'diagnostics.service.checking', 'diagnostics.next.wait');
    case 'noAdapter': return advice('attention', 'diagnostics.service.noAdapter', 'diagnostics.next.adapter', 'openBluetoothSettings');
    case 'unsupported': return advice('attention', 'diagnostics.service.unsupported', 'diagnostics.next.unsupported', 'openBluetoothSettings');
    case 'offline':
    case 'conflict':
    case 'missingBridge':
      return advice('attention', `diagnostics.service.${check.service}`, 'diagnostics.next.setup');
  }
  if (!connection)
    return advice('info', 'diagnostics.noPair', 'diagnostics.next.pair', 'openBluetoothSettings');
  if (!check.connected) {
    if (connection === 'connecting' || connection === 'reconnecting' || connection === 'connected')
      return advice('info', 'diagnostics.controlsWaiting', 'diagnostics.next.wait');
    if (connection === 'attachFailed') {
      // Audio can still have a Windows endpoint even if the controls failed.
      // A friendly name alone does not identify the selected pair.
      if (endpointPresence(check, 'playback') && check.playback)
        return { tone: 'info', title: t('diagnostics.controlsOffline'),
          detail: t('diagnostics.playbackIs', { name: check.playback }) };
      return advice('info', 'diagnostics.controlsOffline', 'home.checkHint');
    }
    if (connection === 'available')
      return advice('info', 'diagnostics.controlsOffline', 'diagnostics.next.controls');
    return advice('info', 'diagnostics.controlsOffline', 'diagnostics.next.connect', 'openBluetoothSettings');
  }
  if (check.virtualDefaultOutsideParity)
    return advice('attention', 'diagnostics.virtualPlayback', 'diagnostics.next.playback', 'openSoundSettings');
  const playback = endpointPresence(check, 'playback');
  if (playback === false)
    return advice('attention', 'diagnostics.noPlayback', 'diagnostics.next.playback', 'openSoundSettings');
  if (check.playbackOnPair === true && check.playbackSilence)
    return check.playbackSilence === 'muted'
      ? advice('attention', 'home.outputMuted', 'diagnostics.next.outputMuted', 'openSoundSettings')
      : advice('attention', 'home.outputZero', 'diagnostics.next.outputZero', 'openSoundSettings');
  if (check.callMuted && endpointPresence(check, 'callInput'))
    return advice('attention', 'diagnostics.callMicMuted', 'diagnostics.next.unmute', 'openSoundSettings');
  if (check.playbackOnPair === false)
    return { tone: 'info', title: t('diagnostics.otherPlayback'), settings: 'openSoundSettings',
      detail: check.playback ? t('diagnostics.playbackIs', { name: check.playback }) : t('diagnostics.next.playback') };
  if (playback === undefined)
    return advice('info', 'diagnostics.controlsReady', 'diagnostics.playbackUnknown', 'openSoundSettings');
  return { tone: 'ready', title: t('diagnostics.controlsReady'), detail: check.playback
    ? t('diagnostics.playbackIs', { name: check.playback }) : t('diagnostics.playbackUnnamed') };
}

export function connectionEventLabel(event: ConnectionEvent): string {
  const label = t(`diagnostics.event.${event.kind}`);
  return event.count > 1 ? t('diagnostics.eventRepeated', { label, count: event.count }) : label;
}

export function spatialPlaybackLabel(summary: SpatialPlaybackSummary | null | undefined): string | null {
  if (summary === undefined) return null; // A host without queue diagnostics supplies no observation.
  if (summary === null) return t('diagnostics.queueNoSession');
  if (summary.shortGaps === 0 && summary.discardedFrames === 0) return t('diagnostics.queueClear');
  const gaps = summary.shortGaps === 1 ? t('diagnostics.queueOneGap') : t('diagnostics.queueGaps', { count: summary.shortGaps });
  const frames = summary.discardedFrames === 1 ? t('diagnostics.queueOneFrame') : t('diagnostics.queueFrames', { count: summary.discardedFrames });
  return t('diagnostics.queueCounts', { gaps, frames });
}

export function checkedService(check: ConnectionCheck) {
  const provider = check.serviceProvider === 'Parity' || check.serviceProvider === 'WPods' ? check.serviceProvider : '';
  const version = /^\d+(?:\.\d+){1,3}$/.test(check.serviceVersion) ? check.serviceVersion : '';
  return [provider, version].filter(Boolean).join(' ');
}

export function checkedAdapter(check: ConnectionCheck) {
  return check.service === 'running' && check.adapter && /^[\dA-F]{4}:[\dA-F]{4}$/i.test(check.adapter)
    ? check.adapter.toUpperCase() : '';
}

export function checkedStereo(check: ConnectionCheck) {
  const s = check.stereoRestart;
  if (!s || !check.connected || check.service !== 'running' || check.serviceProvider !== 'Parity' ||
      !['Pending', 'Accepted', 'Media', 'NoMedia', 'Refused', 'TimedOut', 'Interrupted', 'Skipped', 'InvalidReply'].includes(s.stage) ||
      !Number.isInteger(s.ageSeconds) || s.ageSeconds < 0 || s.ageSeconds > 600 ||
      !Number.isInteger(s.elapsedMs) || s.elapsedMs < 0 || s.elapsedMs >= (s.ageSeconds + 1) * 1000) return null;
  return s;
}

export function connectionReport(version: string, device: Device | null, ready: boolean | undefined,
  route: OutputRoute | null, adapterUnsupported: boolean, restartPending: boolean, reading: ConnectionReading | null,
  lastSpatialPlayback?: SpatialPlaybackSummary | null) {
  const playback = device && route?.id === device.id ? route.defaultOutput : null;
  const output = playback?.onPair;
  const lines = [
    'Parity ' + (/^\d+(?:\.\d+){1,3}$/.test(version) ? version : '(version unavailable)'),
    ...(device?.modelNumber && /^A\d{4}$/.test(device.modelNumber) ? ['Model: ' + device.modelNumber] : []),
    '',
    'App status',
    'Connection: ' + (device?.conn ?? 'no selected device'),
    'Device controls: ' + (ready === undefined ? 'unknown' : ready ? 'ready' : 'waiting'),
    'Last reported Windows default output: ' + (output === undefined ? 'unknown' : output ? 'AirPods' : 'other') +
      (playback?.silence === 'muted' ? ' (muted)' : playback?.silence === 'zeroVolume' ? ' (0% volume)' : ''),
    'Hands-free disabled in settings: ' + (device ? (device.host.disableHandsFree ? 'yes' : 'no') : 'unknown'),
    'Unsupported adapter reported: ' + (adapterUnsupported ? 'yes' : 'no'),
    'Restart pending: ' + (restartPending ? 'yes' : 'no'),
    '',
  ];
  const queue = device && spatialPlaybackLabel(lastSpatialPlayback);
  if (queue) lines.push(t('diagnostics.lastSpatialPlayback') + ': ' + queue, '');
  if (!reading) return [...lines, 'Connection check: no completed check'].join('\n');
  const { check, receivedAt } = reading;
  const provider = checkedService(check);
  const adapter = checkedAdapter(check);
  const stereo = checkedStereo(check);
  const endpoint = (key: Endpoint) => {
    const present = endpointPresence(check, key);
    if (present === undefined) return 'unknown';
    if (!present) return 'unavailable';
    return key === 'callInput' && check.callMuted ? 'muted' : 'available';
  };
  lines.push(
    'Connection check received: ' + receivedAt.toISOString(),
    ...(Number.isInteger(check.windowsBuild) && check.windowsBuild! > 0 ? ['Windows build: ' + check.windowsBuild] : []),
    'Bluetooth service: ' + check.service + (provider ? ' (' + provider + ')' : ''),
    ...(adapter ? ['USB adapter: ' + adapter] : []),
    'AirPods controls at check: ' + (check.connected ? 'connected' : 'disconnected'),
    'Nearby discovery: ' + (check.discovery ?? 'unknown'),
    'Default playback device: ' + endpoint('playback'),
    'Playback on selected pair at check: ' + (check.playbackOnPair === undefined ? 'unknown' : check.playbackOnPair ? 'yes' : 'no') +
      (check.playbackSilence === 'muted' ? ' (muted)' : check.playbackSilence === 'zeroVolume' ? ' (0% volume)' : ''),
    'Default call input: ' + endpoint('callInput'),
    'Default call output: ' + endpoint('callOutput'),
    ...(check.callInputKind && Object.hasOwn({ handsFree: 1, stereo: 1, other: 1 }, check.callInputKind) ?
      ['Call mic route: ' + ({ handsFree: 'AirPods Hands-Free', stereo: 'AirPods stereo mic', other: 'other or unconfirmed' })[check.callInputKind]] : []),
    ...(stereo ? ['After mic stop: ' + stereo.stage + ' at +' + stereo.elapsedMs + ' ms (' + stereo.ageSeconds + 's before check, transport only)'] : []),
    'Spatial playback device: ' + (check.spatialDevice === undefined ? 'unknown' : check.spatialDevice ? 'available' : 'missing'),
    'Windows virtual default outside Parity: ' + (check.virtualDefaultOutsideParity === undefined ? 'unknown' : check.virtualDefaultOutsideParity ? 'yes' : 'no'),
  );
  if (check.events?.length) {
    lines.push('', 'Recent device activity (newest first)',
      ...check.events.map(event => `- ${event.ageSeconds}s before check · ${connectionEventLabel(event)}`));
  }
  return lines.join('\n');
}
