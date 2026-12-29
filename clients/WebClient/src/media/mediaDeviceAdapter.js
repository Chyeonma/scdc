// Dual-mode device adapter for E4-03 (simulated or real browser WebRTC devices).
// Stops old tracks before switching and strips screen-share audio tracks per DEC-102.

export const SIMULATED_DEVICES = Object.freeze({
  microphones: [
    { deviceId: 'sim-mic-1', label: 'Micro tích hợp (mô phỏng)' },
    { deviceId: 'sim-mic-2', label: 'Tai nghe USB (mô phỏng)' },
  ],
  cameras: [
    { deviceId: 'sim-cam-1', label: 'Webcam laptop 720p (mô phỏng)' },
    { deviceId: 'sim-cam-2', label: 'Camera rời 1080p (mô phỏng)' },
  ],
});

function stopStream(stream) {
  if (!stream) return;
  for (const track of stream.getTracks()) {
    try {
      track.stop();
    } catch {
      // Ignore already-ended tracks.
    }
  }
}

export function createMediaDeviceAdapter(options = {}) {
  let mode = options.mode === 'browser' ? 'browser' : 'simulated';
  let activeStreams = { microphone: null, camera: null, screen: null };
  let onTrackEnded = options.onTrackEnded || (() => {});
  let onDevicesChanged = options.onDevicesChanged || (() => {});
  let deviceChangeBound = null;

  function setMode(nextMode) {
    stopAll();
    mode = nextMode === 'browser' ? 'browser' : 'simulated';
    return mode;
  }

  function getMode() {
    return mode;
  }

  async function listDevices() {
    if (mode !== 'browser' || !globalThis.navigator?.mediaDevices?.enumerateDevices) {
      return {
        microphones: [...SIMULATED_DEVICES.microphones],
        cameras: [...SIMULATED_DEVICES.cameras],
        labelsHidden: false,
      };
    }
    const list = await globalThis.navigator.mediaDevices.enumerateDevices();
    const microphones = list
      .filter((d) => d.kind === 'audioinput')
      .map((d, idx) => ({ deviceId: d.deviceId || `mic-${idx}`, label: d.label || `Micro ${idx + 1} (chưa cấp quyền nhãn)` }));
    const cameras = list
      .filter((d) => d.kind === 'videoinput')
      .map((d, idx) => ({ deviceId: d.deviceId || `cam-${idx}`, label: d.label || `Camera ${idx + 1} (chưa cấp quyền nhãn)` }));
    const labelsHidden = list.some((d) => (d.kind === 'audioinput' || d.kind === 'videoinput') && !d.label);
    return { microphones, cameras, labelsHidden };
  }

  function bindDeviceChange() {
    if (!globalThis.navigator?.mediaDevices?.addEventListener) return;
    if (deviceChangeBound) return;
    deviceChangeBound = () => onDevicesChanged();
    globalThis.navigator.mediaDevices.addEventListener('devicechange', deviceChangeBound);
  }

  function unbindDeviceChange() {
    if (!deviceChangeBound || !globalThis.navigator?.mediaDevices?.removeEventListener) return;
    globalThis.navigator.mediaDevices.removeEventListener('devicechange', deviceChangeBound);
    deviceChangeBound = null;
  }

  function attachEndedListener(kind, stream) {
    const [track] = kind === 'microphone' ? stream.getAudioTracks() : stream.getVideoTracks();
    if (!track) return;
    track.addEventListener('ended', () => {
      if (activeStreams[kind] === stream) {
        activeStreams[kind] = null;
        onTrackEnded(kind, kind === 'screen' ? 'browser_stopped' : 'device_unplugged');
      }
    });
  }

  async function acquireMicrophone(deviceId) {
    stopStream(activeStreams.microphone);
    activeStreams.microphone = null;
    if (mode !== 'browser') {
      const device = SIMULATED_DEVICES.microphones.find((d) => d.deviceId === deviceId) || SIMULATED_DEVICES.microphones[0];
      return { ok: true, stream: null, deviceId: device.deviceId, deviceLabel: device.label };
    }
    if (!globalThis.navigator?.mediaDevices?.getUserMedia) {
      return { ok: false, errorCode: 'NotSupportedError', message: 'Trình duyệt không hỗ trợ getUserMedia.' };
    }
    try {
      const stream = await globalThis.navigator.mediaDevices.getUserMedia({
        audio: deviceId ? { deviceId: { exact: deviceId } } : true,
        video: false,
      });
      activeStreams.microphone = stream;
      attachEndedListener('microphone', stream);
      const track = stream.getAudioTracks()[0];
      return {
        ok: true,
        stream,
        deviceId: track?.getSettings?.().deviceId || deviceId || 'default',
        deviceLabel: track?.label || 'Micro trình duyệt',
      };
    } catch (error) {
      return {
        ok: false,
        errorCode: error?.name || 'DeviceError',
        message: error?.message || 'Không mở được micro. Hãy kiểm tra quyền thiết bị của trình duyệt.',
      };
    }
  }

  async function acquireCamera(deviceId) {
    stopStream(activeStreams.camera);
    activeStreams.camera = null;
    if (mode !== 'browser') {
      const device = SIMULATED_DEVICES.cameras.find((d) => d.deviceId === deviceId) || SIMULATED_DEVICES.cameras[0];
      return { ok: true, stream: null, deviceId: device.deviceId, deviceLabel: device.label };
    }
    if (!globalThis.navigator?.mediaDevices?.getUserMedia) {
      return { ok: false, errorCode: 'NotSupportedError', message: 'Trình duyệt không hỗ trợ getUserMedia.' };
    }
    try {
      const stream = await globalThis.navigator.mediaDevices.getUserMedia({
        audio: false,
        video: deviceId ? { deviceId: { exact: deviceId } } : true,
      });
      activeStreams.camera = stream;
      attachEndedListener('camera', stream);
      const track = stream.getVideoTracks()[0];
      return {
        ok: true,
        stream,
        deviceId: track?.getSettings?.().deviceId || deviceId || 'default',
        deviceLabel: track?.label || 'Camera trình duyệt',
      };
    } catch (error) {
      return {
        ok: false,
        errorCode: error?.name || 'DeviceError',
        message: error?.message || 'Không mở được camera. Hãy kiểm tra quyền thiết bị của trình duyệt.',
      };
    }
  }

  async function acquireScreen() {
    // Must be invoked directly from the click handler before any network await.
    stopStream(activeStreams.screen);
    activeStreams.screen = null;
    if (mode !== 'browser') {
      return { ok: true, stream: null, strippedAudioTracks: 0, label: 'Màn hình của bạn (mô phỏng)' };
    }
    if (!globalThis.navigator?.mediaDevices?.getDisplayMedia) {
      return { ok: false, errorCode: 'NotSupportedError', message: 'Trình duyệt không hỗ trợ getDisplayMedia.' };
    }
    try {
      const stream = await globalThis.navigator.mediaDevices.getDisplayMedia({
        video: true,
        audio: false,
      });
      // DEC-102: Stop any audio track even if a browser/OS returns one.
      const audioTracks = stream.getAudioTracks();
      for (const track of audioTracks) {
        track.stop();
        stream.removeTrack(track);
      }
      activeStreams.screen = stream;
      attachEndedListener('screen', stream);
      const videoTrack = stream.getVideoTracks()[0];
      return {
        ok: true,
        stream,
        strippedAudioTracks: audioTracks.length,
        label: videoTrack?.label || 'Màn hình chia sẻ',
      };
    } catch (error) {
      return {
        ok: false,
        errorCode: error?.name || 'ScreenError',
        message: error?.message || 'Đã hủy chọn màn hình hoặc bị từ chối quyền.',
      };
    }
  }

  function stopSource(kind) {
    stopStream(activeStreams[kind]);
    activeStreams[kind] = null;
  }

  function setTrackEnabled(kind, enabled) {
    const stream = activeStreams[kind];
    if (!stream) return;
    const tracks = kind === 'microphone' ? stream.getAudioTracks() : stream.getVideoTracks();
    for (const track of tracks) track.enabled = Boolean(enabled);
  }

  function stopAll() {
    stopStream(activeStreams.microphone);
    stopStream(activeStreams.camera);
    stopStream(activeStreams.screen);
    activeStreams = { microphone: null, camera: null, screen: null };
  }

  return {
    getMode,
    setMode,
    listDevices,
    bindDeviceChange,
    unbindDeviceChange,
    acquireMicrophone,
    acquireCamera,
    acquireScreen,
    stopSource,
    setTrackEnabled,
    stopAll,
  };
}

