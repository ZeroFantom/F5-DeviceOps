import { hubEvents } from '../../config/protocol.ts';
import { limits } from '../../config/runtime.ts';

export type Hint = typeof hubEvents.fleet | typeof hubEvents.events;
export type Listener = (hint: Hint) => void;

const separator = '\x1e';
const subscriptionId = 'subscribe';
const frameType = { invocation: 1, completion: 3, ping: 6, close: 7 } as const;

export const handshake = { protocol: 'json', version: 1 };
export const ping = { type: frameType.ping };

/** Only the first invocation after the handshake carries the credential. */
export function subscribeAdmin(token: string) {
  return {
    type: frameType.invocation,
    invocationId: subscriptionId,
    target: 'SubscribeAdmin',
    arguments: [token],
  };
}

export function encode(message: object): string {
  return JSON.stringify(message) + separator;
}

type Frame = Record<string, unknown>;
type Transition = 'subscribe' | 'ready' | 'ignore' | 'close' | Hint;
type Phase = 'handshake' | 'subscribing' | 'ready';

/** Decode the JSON stream independently of WebSocket packet boundaries. */
export class SignalFrames {
  private buffer = '';
  private phase: Phase = 'handshake';

  get ready() {
    return this.phase === 'ready';
  }
  get negotiated() {
    return this.phase !== 'handshake';
  }

  *receive(data: unknown): Generator<Transition> {
    if (typeof data !== 'string' || this.buffer.length + data.length > limits.hubBuffer) {
      yield 'close';
      return;
    }
    this.buffer += data;
    let end: number;
    while ((end = this.buffer.indexOf(separator)) >= 0) {
      const raw = this.buffer.slice(0, end);
      this.buffer = this.buffer.slice(end + separator.length);
      const transition = this.accept(raw);
      if (transition === 'ignore') continue;
      yield transition;
      if (transition === 'close') return;
    }
  }

  private accept(raw: string): Transition {
    let frame: Frame;
    try {
      frame = JSON.parse(raw);
    } catch {
      return 'close';
    }
    if (!frame || typeof frame !== 'object' || Array.isArray(frame)) return 'close';
    if (this.phase === 'handshake') {
      if (frame.error || frame.type !== undefined) return 'close';
      this.phase = 'subscribing';
      return 'subscribe';
    }
    if (frame.type === frameType.completion && frame.invocationId === subscriptionId) {
      if (this.ready || frame.error || frame.result !== true) return 'close';
      this.phase = 'ready';
      return 'ready';
    }
    if (
      frame.type === frameType.invocation &&
      this.ready &&
      (frame.target === hubEvents.fleet || frame.target === hubEvents.events)
    ) {
      return frame.target;
    }
    return frame.type === frameType.close ? 'close' : 'ignore';
  }
}
