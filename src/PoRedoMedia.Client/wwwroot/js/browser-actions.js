// Browser actions Blazor cannot do itself. Kept small on purpose.

// Scripts only one screen uses are loaded the first time that screen asks (Services/Scripts.cs), not on every page.
// Each is fetched once; later asks share the same promise.
window.poLoad = (() => {
    const loaded = new Map();
    return (src) => {
        if (!loaded.has(src)) {
            loaded.set(src, new Promise((resolve, reject) => {
                const script = document.createElement('script');
                script.src = src;
                script.onload = () => resolve();
                script.onerror = () => { loaded.delete(src); reject(new Error(`Could not load ${src}`)); };
                document.head.appendChild(script);
            }));
        }
        return loaded.get(src);
    };
})();
window.poMedia = {
    // Sends the chosen file straight from the browser to storage. The file never passes through
    // .NET memory, which matters for a 200 MB video.
    // With several files chosen, <index> says which one.
    upload(input, url, progress, index = 0) {
        return new Promise((resolve) => {
            const file = input.files && input.files[index];
            if (!file) { resolve(false); return; }
            const xhr = new XMLHttpRequest();
            xhr.open('PUT', url);
            xhr.setRequestHeader('x-ms-blob-type', 'BlockBlob');
            xhr.upload.onprogress = (e) => {
                if (!e.lengthComputable) return;
                progress.invokeMethodAsync('Report', Math.round(e.loaded / e.total * 100));
            };
            xhr.onload = () => resolve(xhr.status >= 200 && xhr.status < 300);
            xhr.onerror = () => resolve(false);
            xhr.send(file);
        });
    },

    // How long the chosen video is, in seconds, from its header. -1 for anything that is not a
    // video this browser can read; the server decides about those.
    videoSeconds(input, index = 0) {
        const file = input.files && input.files[index];
        if (!file || !file.type.startsWith('video/')) return Promise.resolve(-1);
        return new Promise((resolve) => {
            const video = document.createElement('video');
            const url = URL.createObjectURL(file);
            const done = (seconds) => { URL.revokeObjectURL(url); resolve(seconds); };
            video.preload = 'metadata';
            video.onloadedmetadata = () => done(isFinite(video.duration) ? video.duration : -1);
            video.onerror = () => done(-1);
            video.src = url;
        });
    },

    // Samples a frame every few seconds from the video file still held by the input, and posts
    // them for analysis. Done here, not in .NET: the frames are megabytes of image data that
    // would otherwise be copied into and out of the WASM heap. A frame that looks like the last
    // one kept is skipped, so a static video costs a few frames of vision instead of forty.
    // Resolves to the number of moments found, or -1 when the browser could not read the video
    // (the server then samples the frames itself).
    async analyseVideo(input, mediaId, index = 0) {
        const file = input.files && input.files[index];
        if (!file) return -1;
        const video = document.createElement('video');
        video.muted = true;
        video.preload = 'auto';
        const url = URL.createObjectURL(file);
        try {
            await new Promise((resolve, reject) => {
                video.onloadedmetadata = resolve;
                video.onerror = reject;
                video.src = url;
            });
            if (!isFinite(video.duration) || video.duration <= 0) return -1;

            const every = Math.max(3, video.duration / 40);
            const scale = Math.min(1, 512 / video.videoWidth);
            const canvas = document.createElement('canvas');
            canvas.width = Math.round(video.videoWidth * scale);
            canvas.height = Math.round(video.videoHeight * scale);
            const context = canvas.getContext('2d');
            const tiny = document.createElement('canvas');
            tiny.width = tiny.height = 16;
            const tinyContext = tiny.getContext('2d', { willReadFrequently: true });
            const frames = [], timestamps = [];
            let last = null;
            for (let t = Math.min(0.5, video.duration / 2); t < video.duration; t += every) {
                await new Promise((resolve) => { video.onseeked = resolve; video.currentTime = t; });
                tinyContext.drawImage(video, 0, 0, 16, 16);
                const look = tinyContext.getImageData(0, 0, 16, 16).data;
                if (last && window.poMedia.frameDifference(look, last) < 6) continue;
                last = look;
                context.drawImage(video, 0, 0, canvas.width, canvas.height);
                frames.push(canvas.toDataURL('image/jpeg', 0.7));
                timestamps.push(t);
            }

            const response = await window.poMedia.post(`api/media/${mediaId}/frames`, { frames, timestamps });
            return response.ok ? (await response.json()).momentsFound : -1;
        } catch {
            return -1;
        } finally {
            URL.revokeObjectURL(url);
        }
    },

    // Mean brightness change between two 16x16 frames, 0 to 255.
    frameDifference(a, b) {
        let sum = 0;
        for (let i = 0; i < a.length; i += 4) {
            sum += Math.abs((a[i] + a[i + 1] + a[i + 2]) - (b[i] + b[i + 1] + b[i + 2])) / 3;
        }
        return sum / (a.length / 4);
    },

    // A JSON write with the antiforgery token, for the calls made from here rather than .NET.
    async post(path, body) {
        const token = (await (await fetch('api/antiforgery/token')).json()).token;
        return fetch(path, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token },
            body: JSON.stringify(body),
        });
    },

    // Drop, paste and the camera all hand their file to the picker's own file input, so one
    // upload path serves every way of choosing media.
    setFile(input, file) {
        window.poMedia.setFiles(input, [file]);
    },

    // The same for several files at once, for an input that takes several (a movie's films).
    setFiles(input, files) {
        const transfer = new DataTransfer();
        for (const file of files) transfer.items.add(file);
        input.files = transfer.files;
        input.dispatchEvent(new Event('change', { bubbles: true }));
    },

    // A still picture over the upload limit (a 50 MP phone photo) is redrawn as a JPEG no more than
    // <maxSide> px on its longest edge, as the phone app does, and put back in the input in place of
    // the original, without raising a change. Resolves to the new size in bytes, or -1 when it could
    // not be made small enough (the server then says why).
    async fitImage(input, index = 0, maxBytes = 10 * 1024 * 1024, maxSide = 4096) {
        const file = input.files && input.files[index];
        if (!file) return -1;
        let bitmap;
        try {
            bitmap = await createImageBitmap(file, { imageOrientation: 'from-image' });
        } catch {
            return -1;
        }
        const scale = Math.min(1, maxSide / Math.max(bitmap.width, bitmap.height));
        const canvas = document.createElement('canvas');
        canvas.width = Math.round(bitmap.width * scale);
        canvas.height = Math.round(bitmap.height * scale);
        canvas.getContext('2d').drawImage(bitmap, 0, 0, canvas.width, canvas.height);
        bitmap.close();
        for (const quality of [0.9, 0.8, 0.7]) {
            const blob = await new Promise((resolve) => canvas.toBlob(resolve, 'image/jpeg', quality));
            if (!blob || blob.size > maxBytes) continue;
            const name = file.name.replace(/\.[^.]*$/, '') + '.jpg';
            const transfer = new DataTransfer();
            [...input.files].forEach((f, i) => transfer.items.add(i === index ? new File([blob], name, { type: 'image/jpeg' }) : f));
            input.files = transfer.files;
            return blob.size;
        }
        return -1;
    },

    // Empties a file input, so choosing the same file again raises a change.
    clearFile(input) {
        if (input) input.value = '';
    },

    // Makes a region accept dropped files, and the page accept pasted images, for one input.
    // The listeners are remembered on the region so releaseDropAndPaste can remove them.
    acceptDropAndPaste(zone, input) {
        const over = (e) => {
            e.preventDefault();
            zone.classList.add('dragging');
        };
        const leave = () => {
            zone.classList.remove('dragging');
        };
        const drop = (e) => {
            e.preventDefault();
            zone.classList.remove('dragging');
            const files = [...(e.dataTransfer ? e.dataTransfer.files : [])];
            // Disabled means an upload is going. The upload reads the input's file as it goes, so
            // swapping it now would analyse the new file under the first one's name.
            if (files.length && !input.disabled) window.poMedia.setFiles(input, input.multiple ? files : files.slice(0, 1));
        };
        const paste = (e) => {
            const file = [...(e.clipboardData ? e.clipboardData.files : [])][0];
            if (file && !input.disabled && document.body.contains(input)) {
                window.poMedia.setFile(input, file);
            }
        };
        zone.addEventListener('dragover', over);
        zone.addEventListener('dragleave', leave);
        zone.addEventListener('drop', drop);
        document.addEventListener('paste', paste);
        zone._poIntake = { over, leave, drop, paste };
    },

    releaseDropAndPaste(zone) {
        const intake = zone && zone._poIntake;
        if (!intake) return;
        zone.removeEventListener('dragover', intake.over);
        zone.removeEventListener('dragleave', intake.leave);
        zone.removeEventListener('drop', intake.drop);
        document.removeEventListener('paste', intake.paste);
        delete zone._poIntake;
    },

    // A file another app shared to this one. The service worker kept it; this hands it to the
    // picker's input like any other chosen file. Resolves to whether there was one.
    async takeShared(input) {
        try {
            const cache = await caches.open('po-share-target');
            const response = await cache.match('/shared-file');
            if (!response) return false;
            await cache.delete('/shared-file');
            const blob = await response.blob();
            const name = decodeURIComponent(response.headers.get('X-File-Name') || 'shared');
            window.poMedia.setFile(input, new File([blob], name, { type: blob.type }));
            return true;
        } catch {
            return false;
        }
    },

    hasCamera() {
        return Boolean(navigator.mediaDevices && navigator.mediaDevices.getUserMedia);
    },

    canRecordVideo() {
        return Boolean(navigator.mediaDevices && navigator.mediaDevices.getUserMedia && window.MediaRecorder);
    },

    async startCamera(video, withAudio = false) {
        try {
            video.muted = true;
            const facing = withAudio ? 'user' : 'environment';
            const preferred = {
                video: { facingMode: facing, width: { ideal: 1280 }, height: { ideal: 720 }, frameRate: { ideal: 30, max: 30 } },
                audio: withAudio,
            };
            try {
                video.srcObject = await navigator.mediaDevices.getUserMedia(preferred);
            } catch {
                try {
                    video.srcObject = await navigator.mediaDevices.getUserMedia({ video: { facingMode: facing }, audio: withAudio });
                } catch {
                    if (!withAudio) throw;
                    // Fall back to video-only when no mic is present or microphone access is denied.
                    video.srcObject = await navigator.mediaDevices.getUserMedia({ video: { facingMode: 'user' }, audio: false });
                }
            }
            await video.play();
            return true;
        } catch {
            return false;
        }
    },

    // Finds dropped-MJPEG horizontal flat-grey bands (RGB ~128,128,128) in an RGBA pixel buffer.
    // Returns merged [top, bottom] row pairs expanded by +-2px to cover JPEG/chroma ringing.
    findGlitchBands(data, w, h) {
        if (!data || w < 32 || h < 8) return [];
        const samples = 24;
        const xs = [];
        const xStart = Math.floor(w * 0.06);
        const xSpan = Math.max(1, Math.floor(w * 0.88));
        for (let k = 0; k < samples; k++) {
            xs.push(Math.min(w - 1, xStart + Math.floor((k * xSpan) / (samples - 1))));
        }

        const isGlitchRow = new Uint8Array(h);
        for (let y = 0; y < h; y++) {
            const rowOff = y * w * 4;
            let grey = 0;
            let diffSum = 0;
            let prevR = 0;
            for (let k = 0; k < samples; k++) {
                const p = rowOff + xs[k] * 4;
                const r = data[p];
                const g = data[p + 1];
                const b = data[p + 2];
                if (r >= 108 && r <= 148 && Math.abs(r - g) <= 12 && Math.abs(g - b) <= 12) grey++;
                if (k > 0) diffSum += Math.abs(r - prevR);
                prevR = r;
            }
            const avgDiff = diffSum / (samples - 1);
            if (grey >= samples - 1 && avgDiff < 5.0) isGlitchRow[y] = 1;
        }

        const maxBand = Math.max(48, Math.round(h * 0.14));
        const raw = [];
        let y = 0;
        while (y < h) {
            if (!isGlitchRow[y]) { y++; continue; }
            const top = y;
            while (y < h && isGlitchRow[y]) y++;
            const bottom = y - 1;
            const bandH = bottom - top + 1;
            if (bandH >= 2 && bandH <= maxBand) {
                raw.push([Math.max(0, top - 2), Math.min(h - 1, bottom + 2)]);
            }
        }

        if (raw.length <= 1) return raw;
        const merged = [raw[0]];
        for (let i = 1; i < raw.length; i++) {
            const last = merged[merged.length - 1];
            if (raw[i][0] <= last[1] + 1) last[1] = Math.max(last[1], raw[i][1]);
            else merged.push(raw[i]);
        }
        return merged;
    },

    // Replaces detected horizontal grey glitch bands using the previous clean canvas when available,
    // otherwise linearly interpolates vertically between the neighboring clean rows.
    repairCanvasGlitch(ctx, prevCanvas, w, h) {
        const img = ctx.getImageData(0, 0, w, h);
        const bands = window.poMedia.findGlitchBands(img.data, w, h);
        if (bands.length === 0) return false;

        if (prevCanvas) {
            for (const [top, bottom] of bands) {
                const bh = bottom - top + 1;
                ctx.drawImage(prevCanvas, 0, top, w, bh, 0, top, w, bh);
            }
            return true;
        }

        const data = img.data;
        const stride = w * 4;
        for (const [top, bottom] of bands) {
            const srcTop = top > 0 ? top - 1 : Math.min(h - 1, bottom + 1);
            const srcBot = bottom < h - 1 ? bottom + 1 : Math.max(0, top - 1);
            const topOff = srcTop * stride;
            const botOff = srcBot * stride;
            const span = (bottom - top) + 2;
            for (let y = top; y <= bottom; y++) {
                const t = top > 0 && bottom < h - 1 ? (y - top + 1) / span : (top === 0 ? 1 : 0);
                const rowOff = y * stride;
                for (let x = 0; x < stride; x += 4) {
                    data[rowOff + x] = Math.round(data[topOff + x] * (1 - t) + data[botOff + x] * t);
                    data[rowOff + x + 1] = Math.round(data[topOff + x + 1] * (1 - t) + data[botOff + x + 1] * t);
                    data[rowOff + x + 2] = Math.round(data[topOff + x + 2] * (1 - t) + data[botOff + x + 2] * t);
                    data[rowOff + x + 3] = 255;
                }
            }
        }
        ctx.putImageData(img, 0, 0);
        return true;
    },

    stopCamera(video) {
        if (!video) return;
        const rec = video._poRecorder;
        if (rec) {
            rec.cancelled = true;
            rec.cleanup();
            delete video._poRecorder;
            if (rec.recorder.state !== 'inactive') {
                try { rec.recorder.stop(); } catch { }
            }
        }
        (video.srcObject ? video.srcObject.getTracks() : []).forEach((track) => track.stop());
        video.srcObject = null;
    },

    startRecording(video, input, maxSeconds = 120) {
        if (!video || !video.srcObject || !window.MediaRecorder) return false;
        const w = Math.max(2, (video.videoWidth || 640) & ~1);
        const h = Math.max(2, (video.videoHeight || 480) & ~1);

        const canvas = document.createElement('canvas');
        canvas.width = w;
        canvas.height = h;
        const ctx = canvas.getContext('2d', { willReadFrequently: true });

        const prevCanvas = document.createElement('canvas');
        prevCanvas.width = w;
        prevCanvas.height = h;
        const prevCtx = prevCanvas.getContext('2d');
        let hasPrev = false;

        if (video.readyState >= 2) {
            ctx.drawImage(video, 0, 0, w, h);
            if (!window.poMedia.repairCanvasGlitch(ctx, null, w, h)) {
                prevCtx.drawImage(canvas, 0, 0);
                hasPrev = true;
            }
        }

        const canvasStream = canvas.captureStream(30);
        const tracks = [...canvasStream.getVideoTracks(), ...video.srcObject.getAudioTracks()];
        const recordStream = new MediaStream(tracks);

        const preferred = [
            'video/mp4;codecs=avc1.42E01E,mp4a.40.2',
            'video/mp4',
            'video/webm;codecs=h264,opus',
            'video/webm;codecs=vp8,opus',
            'video/webm',
        ];
        const mimeType = preferred.find((t) => MediaRecorder.isTypeSupported(t));
        let recorder;
        try {
            recorder = new MediaRecorder(recordStream, mimeType ? { mimeType, videoBitsPerSecond: 4_000_000 } : { videoBitsPerSecond: 4_000_000 });
        } catch {
            try {
                recorder = new MediaRecorder(recordStream, mimeType ? { mimeType } : undefined);
            } catch {
                canvasStream.getTracks().forEach((t) => t.stop());
                return false;
            }
        }

        const chunks = [];
        let stopped = false;
        let frameHandle = null;
        const useVfc = typeof video.requestVideoFrameCallback === 'function';

        const pump = () => {
            if (stopped) return;
            if (video.readyState >= 2) {
                ctx.drawImage(video, 0, 0, w, h);
                const glitched = window.poMedia.repairCanvasGlitch(ctx, hasPrev ? prevCanvas : null, w, h);
                if (!glitched) {
                    prevCtx.drawImage(canvas, 0, 0);
                    hasPrev = true;
                }
            }
            frameHandle = useVfc ? video.requestVideoFrameCallback(pump) : requestAnimationFrame(pump);
        };

        const state = {
            recorder,
            cancelled: false,
            timer: null,
            cleanup() {
                if (stopped) return;
                stopped = true;
                clearTimeout(state.timer);
                if (frameHandle !== null) {
                    if (useVfc && typeof video.cancelVideoFrameCallback === 'function') video.cancelVideoFrameCallback(frameHandle);
                    else cancelAnimationFrame(frameHandle);
                    frameHandle = null;
                }
                canvasStream.getTracks().forEach((t) => t.stop());
            },
        };
        video._poRecorder = state;

        recorder.ondataavailable = (e) => {
            if (e.data && e.data.size > 0) chunks.push(e.data);
        };
        recorder.onstop = () => {
            state.cleanup();
            if (video._poRecorder === state) delete video._poRecorder;
            const cancelled = state.cancelled;
            window.poMedia.stopCamera(video);
            if (!cancelled && chunks.length > 0 && input && !input.disabled) {
                const type = recorder.mimeType || mimeType || 'video/webm';
                const ext = type.startsWith('video/mp4') ? '.mp4' : '.webm';
                const blob = new Blob(chunks, { type });
                window.poMedia.setFile(input, new File([blob], `webcam-${Date.now()}${ext}`, { type: blob.type }));
            }
        };

        frameHandle = useVfc ? video.requestVideoFrameCallback(pump) : requestAnimationFrame(pump);
        state.timer = setTimeout(() => window.poMedia.stopRecording(video, false), Math.max(1, maxSeconds) * 1000);
        recorder.start(1000);
        return true;
    },

    stopRecording(video, cancel = false) {
        const state = video && video._poRecorder;
        if (state) {
            clearTimeout(state.timer);
            state.cancelled = Boolean(cancel);
            if (state.recorder.state !== 'inactive') {
                state.recorder.stop();
                return;
            }
            state.cleanup();
        }
        window.poMedia.stopCamera(video);
    },

    // Takes the current camera frame as a JPEG file and hands it to the picker's input.
    // Retries briefly if a dropped USB-webcam grey bar is present; repairs on the last try.
    takePhoto(video, input) {
        const canvas = document.createElement('canvas');
        canvas.width = video.videoWidth || 640;
        canvas.height = video.videoHeight || 480;
        const ctx = canvas.getContext('2d', { willReadFrequently: true });
        const maxAttempts = 6;

        return new Promise((resolve) => {
            const capture = (attempt) => {
                ctx.drawImage(video, 0, 0, canvas.width, canvas.height);
                const img = ctx.getImageData(0, 0, canvas.width, canvas.height);
                const hasGlitch = window.poMedia.findGlitchBands(img.data, canvas.width, canvas.height).length > 0;
                if (hasGlitch && attempt < maxAttempts) {
                    requestAnimationFrame(() => capture(attempt + 1));
                    return;
                }
                if (hasGlitch) window.poMedia.repairCanvasGlitch(ctx, null, canvas.width, canvas.height);

                canvas.toBlob((blob) => {
                    window.poMedia.stopCamera(video);
                    if (!blob) { resolve(false); return; }
                    window.poMedia.setFile(input, new File([blob], `camera-${Date.now()}.jpg`, { type: 'image/jpeg' }));
                    resolve(true);
                }, 'image/jpeg', 0.92);
            };
            capture(1);
        });
    },

    download(url) {
        const a = document.createElement('a');
        a.href = url;
        // Marked as a download, so a refusal is a failed download and not a page of error text
        // in place of the app.
        a.download = '';
        a.rel = 'noopener';
        document.body.appendChild(a);
        a.click();
        a.remove();
    },

    copyText(text) {
        return navigator.clipboard.writeText(text).then(() => true, () => false);
    },

    canShare() {
        return Boolean(navigator.share);
    },

    shareLink(title, text, url) {
        if (!navigator.share) return Promise.resolve(false);
        return navigator.share({ title, text, url }).then(() => true, () => false);
    },

    seekVideo(el, seconds) {
        if (!el || !isFinite(seconds)) return;
        try { el.currentTime = Math.max(0, seconds); } catch { }
    },

    playRange(el, start, end) {
        if (!el) return;
        const stopAt = isFinite(end) ? end : el.duration;
        if (el._poRangeHandler) {
            el.removeEventListener('timeupdate', el._poRangeHandler);
        }
        el._poRangeHandler = () => {
            if (isFinite(stopAt) && el.currentTime >= stopAt) {
                el.pause();
                el.removeEventListener('timeupdate', el._poRangeHandler);
                delete el._poRangeHandler;
            }
        };
        el.addEventListener('timeupdate', el._poRangeHandler);
        try {
            el.currentTime = Math.max(0, start || 0);
            el.play().catch(() => { });
        } catch { }
    },

    // Puts a picture on the clipboard. Browsers only take PNG there, so it is redrawn as one.
    // The clipboard is handed a promise, which keeps the click's permission while the picture loads.
    copyImage(url) {
        if (!navigator.clipboard || !window.ClipboardItem) return Promise.resolve(false);
        // cache: 'no-store': a no-CORS copy of this storage link from an <img>/<audio> must not be reused (CORS check).
        const png = fetch(url, { cache: 'no-store' }).then((r) => r.blob()).then(createImageBitmap).then((bitmap) => {
            const canvas = document.createElement('canvas');
            canvas.width = bitmap.width;
            canvas.height = bitmap.height;
            canvas.getContext('2d').drawImage(bitmap, 0, 0);
            return new Promise((resolve, reject) => canvas.toBlob((blob) => blob ? resolve(blob) : reject(new Error('empty')), 'image/png'));
        });
        return navigator.clipboard.write([new ClipboardItem({ 'image/png': png })]).then(() => true, () => false);
    },

    // Asked when a run starts, never on page load: that is when "tell me when it is done" makes sense.
    askNotify() {
        if ('Notification' in window && Notification.permission === 'default') Notification.requestPermission().catch(() => { });
    },

    // A finished run, for someone who went to another tab: a system notification when allowed,
    // and the tab's title alternating until the tab is looked at again.
    notifyDone(title, body) {
        if (!document.hidden) return;
        if ('Notification' in window && Notification.permission === 'granted') {
            const notice = new Notification(title, { body, icon: 'icons/icon-192.png' });
            notice.onclick = () => { window.focus(); notice.close(); };
        }
        const original = document.title;
        let on = false;
        const timer = setInterval(() => { on = !on; document.title = on ? title : original; }, 1000);
        const stop = () => {
            clearInterval(timer);
            document.title = original;
            document.removeEventListener('visibilitychange', stop);
        };
        document.addEventListener('visibilitychange', stop);
    },

    // Small things remembered in this browser.
    read(key) {
        try { return localStorage.getItem(key); } catch { return null; }
    },

    write(key, value) {
        try {
            if (value === null || value === undefined) localStorage.removeItem(key);
            else localStorage.setItem(key, value);
        } catch { /* private mode: nothing is remembered */ }
    },

    applyFx() {
        const reduced = matchMedia('(prefers-reduced-motion: reduce)').matches;
        const on = window.poMedia.read('poredomedia:fx') !== 'off' && !reduced;
        document.documentElement.classList.toggle('po-fx', on);
        return on;
    },

    releaseMedia(el) {
        if (!el || typeof el.pause !== 'function') return;
        try {
            el.pause();
            el.removeAttribute('src');
            el.load();
        } catch { }
    },
};

window.poMedia.applyFx();
matchMedia('(prefers-reduced-motion: reduce)').addEventListener('change', () => window.poMedia.applyFx());
