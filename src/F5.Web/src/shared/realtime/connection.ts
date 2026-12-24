import { routes, hubEvents } from '../../config/protocol.ts';
import { timing } from '../../config/runtime.ts';
import { type Listener, SignalFrames, encode, handshake, ping, subscribeAdmin } from './protocol.ts';

const settings = timing.hub;

/**
 * One connection per administrator session. A notification invalidates a read model.
 * All reads and commands still pass through the authenticated HTTP API.
 */
export class RealtimeConnection {
  private socket: WebSocket | null = null;
  private stopped = false;
  private retry: number = settings.initialRetry;
  private reconnect?: number;
  private heartbeat?: number;
  private token: string;
  private readonly event: Listener;
  private readonly status: (ready: boolean) => void;

  constructor(token: string, event: Listener, status: (ready: boolean) => void) {
    this.token = token;
    this.event = event;
    this.status = status;
    this.connect();
  }

  /** Dispose timers and credentials even when the handshake has not completed yet. */
  stop() {
    this.stopped = true;
    this.token = '';
    window.clearTimeout(this.reconnect);
    window.clearInterval(this.heartbeat);
    const socket = this.socket;
    this.socket = null;
    socket?.close();
  }

  /** A random offset prevents all open panels reconnecting on the same tick. */
  private schedule() {
    if (this.stopped) return;
    window.clearTimeout(this.reconnect);
    const delay = this.retry + Math.floor(Math.random() * settings.jitter);
    this.reconnect = window.setTimeout(() => this.connect(), delay);
    this.retry = Math.min(settings.maximumRetry, this.retry * 2);
  }

  private connect() {
    if (this.stopped || this.socket) return;
    const scheme = location.protocol === 'https:' ? 'wss:' : 'ws:';
    let socket: WebSocket;
    try {
      socket = new WebSocket(scheme + '//' + location.host + routes.hub);
    } catch {
      this.schedule();
      return;
    }

    this.socket = socket;
    const stream = new SignalFrames();
    let closing = false;
    let last = Date.now();
    const current = () => !this.stopped && !closing && this.socket === socket;
    const send = (frame: object) => {
      if (current() && socket.readyState === WebSocket.OPEN) socket.send(encode(frame));
    };
    const close = () => {
      if (!current()) return;
      closing = true;
      socket.close();
    };
    this.heartbeat = window.setInterval(() => {
      if (!current()) return;
      const timeout = stream.ready ? settings.idleTimeout : settings.handshakeTimeout;
      if (Date.now() - last > timeout) close();
      else if (stream.negotiated) send(ping);
    }, settings.heartbeat);

    socket.onopen = () => send(handshake);
    socket.onmessage = ({ data }) => {
      if (!current()) return;
      last = Date.now();
      for (const transition of stream.receive(data)) {
        if (!current()) return;
        switch (transition) {
          case 'close':
            return close();
          case 'subscribe':
            send(subscribeAdmin(this.token));
            break;
          case 'ready':
            this.connected();
            break;
          case hubEvents.fleet:
          case hubEvents.events:
            this.event(transition);
            break;
        }
      }
    };
    socket.onerror = close;
    socket.onclose = () => {
      if (socket !== this.socket) return;
      window.clearInterval(this.heartbeat);
      this.socket = null;
      this.status(false);
      this.schedule();
    };
  }

  /** Reconcile both projections after reconnect, including updates missed while offline. */
  private connected() {
    this.retry = settings.initialRetry;
    this.status(true);
    this.event(hubEvents.fleet);
    this.event(hubEvents.events);
  }
}
