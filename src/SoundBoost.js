// Only the embedded player's audio output. The account and library views use a separate WebView.
(() => {
    'use strict';
    const app = 'https://player.napovtore.example';
    if (location.origin !== 'https://w.soundcloud.com' || location.pathname !== '/player/' ||
        parent === window || parent !== top || !window.AudioWorkletNode) return;

    // Runs on the audio thread. Same stereo-linked limiter as LoopSource, with a
    // short ramp for slider changes and a transparent path at unity gain.
    function registerLimiter() {
        class Limiter extends AudioWorkletProcessor {
            constructor() {
                super();
                this.level = this.target = this.reduction = 1;
                this.release = 1 - Math.exp(-1 / (0.075 * sampleRate));
                this.step = 1 / (0.008 * sampleRate);
                this.port.onmessage = e => { this.target = e.data; };
            }
            process(inputs, outputs) {
                const source = inputs[0], dest = outputs[0];
                if (!source.length) return true;
                const left = source[0], right = source[1] || left;
                if (this.target === 1 && this.level === 1) {
                    dest[0].set(left);
                    dest[1].set(right);
                    this.reduction = 1;
                    return true;
                }
                for (let i = 0; i < left.length; i++) {
                    this.level += Math.max(-this.step, Math.min(this.step, this.target - this.level));
                    const peak = Math.max(Math.abs(left[i]), Math.abs(right[i])) * this.level;
                    const over = peak - 0.86;
                    const allowed = over > 0 ? (0.86 + 0.12 * over / (over + 0.12)) / peak : 1;
                    this.reduction = Math.min(allowed, this.reduction + (1 - this.reduction) * this.release);
                    const gain = this.level * this.reduction;
                    dest[0][i] = left[i] * gain;
                    dest[1][i] = right[i] * gain;
                }
                return true;
            }
        }
        registerProcessor('napovtore-limiter', Limiter);
    }

    const connect = AudioNode.prototype.connect;
    const disconnect = AudioNode.prototype.disconnect;
    const outputs = new Map();
    let level = 1;

    async function enable(path) {
        const { input, destination } = path;
        const context = input.context;
        path.loading = true;
        let url;
        function fallback() {
            if (context.state === 'closed') return;
            disconnect.call(input);
            connect.call(input, destination);
            path.processor = null;
            parent.postMessage({ npBoost: false }, app);
        }
        try {
            const script = new Blob(['(', registerLimiter.toString(), ')()'], { type: 'text/javascript' });
            url = URL.createObjectURL(script);
            await context.audioWorklet.addModule(url);
            if (context.state === 'closed') return;
            const processor = new AudioWorkletNode(context, 'napovtore-limiter', {
                channelCount: 2, channelCountMode: 'explicit', outputChannelCount: [2]
            });
            processor.onprocessorerror = fallback;
            processor.port.postMessage(level);
            connect.call(processor, destination);
            disconnect.call(input, destination);
            connect.call(input, processor);
            path.processor = processor;
            parent.postMessage({ npBoost: true }, app);
        } catch {
            fallback();
        } finally {
            if (url) URL.revokeObjectURL(url);
        }
    }

    // The widget already owns its media source. Route only the final connections
    // to the speakers through one shared stage per context. Leave all other
    // nodes and offline contexts alone, including the widget's volume controls.
    AudioNode.prototype.connect = function (destination, ...args) {
        if (!(destination instanceof AudioDestinationNode) ||
            !(this.context instanceof AudioContext) || this.context !== destination.context)
            return connect.call(this, destination, ...args);
        let path = outputs.get(destination);
        if (!path) {
            const input = this.context.createGain();
            connect.call(input, destination);
            path = { input, destination };
            outputs.set(destination, path);
            this.context.addEventListener('statechange', () => {
                if (destination.context.state === 'closed') outputs.delete(destination);
            });
            if (level > 1) enable(path);
        }
        connect.call(this, path.input, ...args);
        return destination;
    };
    AudioNode.prototype.disconnect = function (...args) {
        const path = outputs.get(args[0]);
        if (path) args[0] = path.input;
        return disconnect.apply(this, args);
    };

    window.addEventListener('message', e => {
        if (e.source !== parent || e.origin !== app || !Number.isFinite(e.data?.npGain)) return;
        level = Math.max(1, Math.min(3, e.data.npGain));
        for (const path of outputs.values()) {
            if (path.processor) path.processor.port.postMessage(level);
            else if (level > 1 && !path.loading) enable(path);
        }
    });
})();
