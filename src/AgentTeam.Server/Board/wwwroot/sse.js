// Server-sent events read with fetch (EventSource cannot send the Authorization header; research.md R3).
// Resumes with Last-Event-ID after a disconnect; retries 1 s, 2 s, 5 s, then every 10 s.

const BACKOFF_MS = [1000, 2000, 5000, 10000];
export const retryDelay = attempt => BACKOFF_MS[Math.min(attempt, BACKOFF_MS.length - 1)];

/** Incremental SSE parser: push text chunks, get one callback per complete frame {id, event, data}. */
export function createSseParser(onFrame) {
  let buffer = '';
  let frame = { id: null, event: 'message', data: [] };

  function line(text) {
    if (text === '') {
      if (frame.data.length > 0) {
        onFrame({ id: frame.id, event: frame.event, data: frame.data.join('\n') });
      }
      frame = { id: null, event: 'message', data: [] };
      return;
    }
    if (text.startsWith(':')) {
      return; // comment / keep-alive
    }
    const colon = text.indexOf(':');
    const field = colon < 0 ? text : text.slice(0, colon);
    let value = colon < 0 ? '' : text.slice(colon + 1);
    if (value.startsWith(' ')) {
      value = value.slice(1);
    }
    if (field === 'id') frame.id = value;
    else if (field === 'event') frame.event = value;
    else if (field === 'data') frame.data.push(value);
  }

  return {
    push(chunk) {
      buffer += chunk;
      let end;
      while ((end = buffer.search(/\r\n|\r|\n/)) >= 0) {
        const newline = buffer.startsWith('\r\n', end) ? 2 : 1;
        line(buffer.slice(0, end));
        buffer = buffer.slice(end + newline);
      }
    },
  };
}

/**
 * Opens the project's event stream and keeps it open.
 * onEvent(eventDto) for every event; onState('live' | 'reconnecting' | 'unauthorized').
 * Returns { close() }.
 */
export function openStream({ url, token, lastEventId = null, onEvent, onState }) {
  const abort = new AbortController();
  let last = lastEventId;
  let attempt = 0;

  async function connectOnce() {
    const headers = { Authorization: `Bearer ${token}`, Accept: 'text/event-stream' };
    if (last) {
      headers['Last-Event-ID'] = last;
    }
    const res = await fetch(url, { headers, cache: 'no-store', signal: abort.signal });
    if (res.status === 401 || res.status === 403) {
      return 'unauthorized';
    }
    if (!res.ok || !res.body) {
      return 'failed';
    }
    attempt = 0;
    onState('live');
    const parser = createSseParser((frame) => {
      if (frame.id) {
        last = frame.id;
      }
      onEvent(JSON.parse(frame.data));
    });
    const reader = res.body.pipeThrough(new TextDecoderStream()).getReader();
    for (;;) {
      const { value, done } = await reader.read();
      if (done) {
        return 'ended';
      }
      parser.push(value);
    }
  }

  async function run() {
    while (!abort.signal.aborted) {
      let outcome;
      try {
        outcome = await connectOnce();
      } catch {
        outcome = 'failed';
      }
      if (abort.signal.aborted) {
        return;
      }
      if (outcome === 'unauthorized') {
        onState('unauthorized');
        return;
      }
      onState('reconnecting');
      const delay = retryDelay(attempt);
      attempt += 1;
      await new Promise((resolve) => setTimeout(resolve, delay));
    }
  }

  run();
  return { close: () => abort.abort() };
}
