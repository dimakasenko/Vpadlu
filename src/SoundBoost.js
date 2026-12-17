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
                this.limit = false;
                this.tail = 0;
                // Match native/src/surround.rs. Each path has its own delay
                // and damping. No allocations inside the sample loop.
                this.lines = [.0127,.0179,.0247,.0313].map(seconds=>({
                    samples:new Float32Array(Math.round(seconds*sampleRate)), index:0, damped:0
                }));
                this.bass = 1-Math.exp(-2*Math.PI*180/sampleRate);
                this.damping = 1-Math.exp(-2*Math.PI*5700/sampleRate);
                this.spaceStep = 1/(.018*sampleRate);
                this.space = this.pending = this.revision = 0;
                this.resetSpace();
                this.port.onmessage = e => {
                    if (e.data.resetSpace) { this.resetSpace(); return; }
                    this.space = e.data.space;
                    if (this.revision!==e.data.revision) {
                        this.revision=e.data.revision;
                        this.pending=this.space>0 ? this.revision : 0;
                        this.frames=this.inputPower=this.changePower=0;
                    }
                    this.target = e.data.level;
                    if (this.limit && !e.data.eq) this.tail = Math.ceil(.12 * sampleRate);
                    this.limit = e.data.eq;
                };
            }
            resetSpace() {
                for (const line of this.lines) {
                    line.samples.fill(0);
                    line.damped=line.index=0;
                }
                this.mix = this.lowMid = this.lowSide = this.extraL = this.extraR = 0;
            }
            feed(line,x) {
                line.damped += this.damping*(x-line.damped);
                line.samples[line.index]=line.damped;
                if (++line.index===line.samples.length) line.index=0;
            }
            room(l,r) {
                this.mix += Math.max(-this.spaceStep, Math.min(this.spaceStep, this.space-this.mix));
                if (!this.mix) { this.resetSpace(); return; }
                const mid=(l+r)*.5, side=(l-r)*.5, mix=this.mix;
                this.lowMid += this.bass*(mid-this.lowMid);
                this.lowSide += this.bass*(side-this.lowSide);
                const m=mid-this.lowMid, s=side-this.lowSide;
                const lines=this.lines;
                const a=lines[0].samples[lines[0].index], b=lines[1].samples[lines[1].index];
                const c=lines[2].samples[lines[2].index], d=lines[3].samples[lines[3].index];
                const k=.5*(.50+.24*mix), send=.35*s;
                this.feed(lines[0],m+send+k*(a+b+c+d));
                this.feed(lines[1],m-send+k*(a-b+c-d));
                this.feed(lines[2],m-send+k*(a+b-c-d));
                this.feed(lines[3],m+send+k*(a-b-c+d));
                const wet=mix*(.44+.12*mix);
                this.extraL=mix*(.53*s-.14*m)+wet*(.75*a+.38*b-.44*c+.30*d);
                this.extraR=mix*(-.53*s-.14*m)+wet*(.26*a-.51*b+.35*c+.74*d);
            }
            process(inputs, outputs) {
                const source = inputs[0], dest = outputs[0];
                if (!source.length) return true;
                const left = source[0], right = source[1] || left;
                if (!this.limit && !this.tail && this.reduction > .99999 && this.target === 1 && this.level === 1) {
                    dest[0].set(left);
                    dest[1].set(right);
                    this.reduction = 1;
                    return true;
                }
                this.tail = Math.max(0, this.tail - left.length);
                const protect = this.limit || this.tail || this.target > 1 || this.level > 1;
                for (let i = 0; i < left.length; i++) {
                    this.level += Math.max(-this.step, Math.min(this.step, this.target - this.level));
                    if (this.space || this.mix) this.room(left[i],right[i]);
                    const l=left[i]+this.extraL, r=right[i]+this.extraR;
                    const peak = Math.max(Math.abs(l), Math.abs(r)) * this.level;
                    const over = peak - 0.86;
                    const allowed = protect && over > 0 ? (0.86 + 0.12 * over / (over + 0.12)) / peak : 1;
                    this.reduction = Math.min(allowed, this.reduction + (1 - this.reduction) * this.release);
                    const gain = this.level * this.reduction;
                    dest[0][i] = l * gain;
                    dest[1][i] = r * gain;
                    if (this.pending) {
                        const dl=dest[0][i]-left[i]*gain, dr=dest[1][i]-right[i]*gain;
                        this.inputPower+=(left[i]*left[i]+right[i]*right[i])*gain*gain;
                        this.changePower+=dl*dl+dr*dr;
                    }
                }
                // Acknowledge actual audio processing once per change. Compare
                // output with dry audio at identical gain, never forward PCM.
                if (this.pending && (this.frames+=left.length)>=sampleRate*.15) {
                    const delta=this.inputPower>0 ? Math.sqrt(this.changePower/this.inputPower) : 0;
                    this.port.postMessage({applied:this.pending,delta});
                    this.pending=0;
                }
                return true;
            }
        }
        registerProcessor('napovtore-limiter', Limiter);
    }

    const connect = AudioNode.prototype.connect;
    const disconnect = AudioNode.prototype.disconnect;
    const outputs = new Map();
    let level = 1, edges = null;
    let eq = null, eqRevision = 0, space = 0;
    const frequencies = [31,63,125,250,500,1000,2000,4000,8000,16000];
    let speed = 1, media = null;
    function setSpeed(element) {
        if (!(element instanceof HTMLMediaElement)) return;
        media = element;
        try {
            if (element.playbackRate !== speed) element.playbackRate = speed;
            parent.postMessage({npActualSpeed:element.playbackRate},app);
        } catch { parent.postMessage({npActualSpeed:1},app); }
    }
    document.addEventListener('playing', e => setSpeed(e.target), true);

    // A side branch only. Nothing here is inserted into the playback path.
    // No PCM crosses the frame boundary, just 16 peak magnitudes in dB.
    function stopMeter(path) {
        if (!path.analyser) return;
        path.sample = null;
        try { disconnect.call(path.meterSource, path.analyser); } catch {}
        path.analyser = null;
    }
    function meter(path) {
        stopMeter(path);
        if (!edges || path.input.context.state === 'closed') return;
        try {
            const node = path.input.context.createAnalyser();
            node.fftSize = 4096;
            node.smoothingTimeConstant = 0;
            const data = new Float32Array(node.frequencyBinCount);
            const bins = edges.map(hz => Math.min(data.length, Math.ceil(hz * node.fftSize / node.context.sampleRate)));
            const bands = new Array(bins.length - 1);
            path.meterSource = path.trim || path.input;
            connect.call(path.meterSource, node);
            path.analyser = node;
            // The WPF display requests one spectrum per rendered frame. Hidden
            // documents throttle timers, but can still process these messages.
            path.sample = () => {
                if (node.context.state !== 'running') return;
                node.getFloatFrequencyData(data);
                for (let b=0;b<bands.length;b++) {
                    let peak = -200;
                    for (let k=bins[b]; k<bins[b+1]; k++) if (data[k]>peak) peak=data[k];
                    bands[b]=Math.round(peak*10)/10;
                }
                parent.postMessage({npBands:bands},app);
            };
        } catch { stopMeter(path); }
    }

    // Install once, only for a non-flat curve. Changes and bypass use native
    // AudioParam ramps so dragging a fader never tears down a playing graph.
    function installFilters(path) {
        const {input,processor} = path;
        const ctx = input.context;
        const filters = frequencies.map(hz => {
            const node = ctx.createBiquadFilter();
            node.type = 'peaking';
            node.frequency.value = Math.min(hz,ctx.sampleRate*.48);
            node.Q.value = Math.SQRT2;
            node.gain.value = 0;
            return node;
        });
        const trim = ctx.createGain();
        for (let i=0;i<filters.length;i++) connect.call(filters[i],filters[i+1] || trim);
        connect.call(trim,processor);
        connect.call(input,filters[0]);
        disconnect.call(input,processor);
        path.filters = filters;
        path.trim = trim;
        meter(path);
    }

    function update(path) {
        if (!path.processor) {
            if ((eq || level>1) && !path.loading && !path.failed) enable(path);
            return;
        }
        try {
            if (eq && !space && !path.filters) installFilters(path);
            path.processor.port.postMessage({level,eq:!!eq,space,revision:eqRevision});
            if (path.filters && path.applied !== eqRevision) {
                const now = path.input.context.currentTime;
                path.trim.gain.setTargetAtTime(eq ? Math.pow(10,eq[0]/20) : 1, now, .012);
                path.filters.forEach((f,i)=>f.gain.setTargetAtTime(eq ? eq[i+1] : 0,now,.012));
                path.applied = eqRevision;
                if (eq && !space) parent.postMessage({npEqApplied:eqRevision},app);
            }
        } catch { path.fallback(); }
    }

    async function enable(path) {
        const { input, destination } = path;
        const context = input.context;
        path.loading = true;
        let url;
        function fallback() {
            if (context.state === 'closed' || path.failed) return;
            path.failed = true;
            stopMeter(path);
            disconnect.call(input);
            if (path.processor) disconnect.call(path.processor);
            connect.call(input, destination);
            path.trim = path.filters = path.processor = null;
            meter(path);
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
            processor.port.onmessage = e => {
                if (space && e.data.applied===eqRevision && !path.failed)
                    parent.postMessage({npEqApplied:eqRevision,npSpaceDelta:e.data.delta},app);
            };
            path.fallback = processor.onprocessorerror = fallback;
            path.processor = processor;
            connect.call(processor, destination);
            disconnect.call(input, destination);
            connect.call(input, processor);
            update(path);
            if (!path.failed) parent.postMessage({ npBoost: true }, app);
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
        if (this instanceof MediaElementAudioSourceNode) setSpeed(this.mediaElement);
        if (!(destination instanceof AudioDestinationNode) ||
            !(this.context instanceof AudioContext) || this.context !== destination.context)
            return connect.call(this, destination, ...args);
        let path = outputs.get(destination);
        if (!path) {
            const input = this.context.createGain();
            connect.call(input, destination);
            path = { input, destination };
            outputs.set(destination, path);
            meter(path);
            this.context.addEventListener('statechange', () => {
                if (destination.context.state === 'closed') {
                    stopMeter(path);
                    outputs.delete(destination);
                }
            });
            update(path);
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
        if (e.source !== parent || e.origin !== app) return;
        if (e.data?.npResetSpace === true) {
            for (const path of outputs.values()) path.processor?.port.postMessage({resetSpace:true});
            return;
        }
        if (e.data?.npSample === true) {
            for (const path of outputs.values()) path.sample?.();
            return;
        }
        if (Number.isFinite(e.data?.npSpeed)) {
            speed = Math.max(.5,Math.min(2,e.data.npSpeed));
            setSpeed(media || document.querySelector('audio,video'));
            return;
        }
        if (e.data?.npMeter === null || (Array.isArray(e.data?.npMeter) &&
            e.data.npMeter.length === 17 && e.data.npMeter.every(Number.isFinite))) {
            edges = e.data.npMeter;
            for (const path of outputs.values()) meter(path);
            return;
        }
        if (Number.isSafeInteger(e.data?.npEqRevision) && e.data.npEqRevision>eqRevision) {
            const values=e.data.npEq;
            if (values!==null && (!Array.isArray(values) || values.length!==11 ||
                !values.every(v=>Number.isFinite(v) && Math.abs(v)<=12))) return;
            const percent=e.data.npSpace;
            if (!Number.isInteger(percent) || percent<0 || percent>100) return;
            space=values ? percent/100 : 0;
            eq = values;
            eqRevision = e.data.npEqRevision;
        } else if (Number.isFinite(e.data?.npGain)) {
            level = Math.max(1, Math.min(3, e.data.npGain));
        } else return;
        for (const path of outputs.values()) update(path);
    });
})();
