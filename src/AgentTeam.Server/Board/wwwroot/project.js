import { createRefresh } from './refresh.js';
import { retryDelay } from './sse.js';

function retry(timers, visit, attempt) {
  return new Promise(resolve => {
    const timer = timers.setTimeout(resolve, retryDelay(attempt));
    visit.cancelRetry = () => {
      timers.clearTimeout(timer);
      resolve();
    };
  });
}

// An old refusal must never revoke the next project's answer capability.
async function answer(isCurrent, send) {
  if (!isCurrent()) return false;
  try {
    await send();
    return isCurrent();
  } catch (error) {
    if (!isCurrent()) return false;
    throw error;
  }
}

function closeUpdates(visit) {
  visit?.cancelRetry?.();
  visit?.scheduler?.dispose();
  visit?.stream?.close();
}

// Each visit owns its timers and stream. A project ID alone cannot distinguish A → B → A.
export function createProjectLifecycle({ timers, clock, read, reset, render, ready, refreshRelated, periodic, subscribe, onError }) {
  let current;

  // Board access and answer access are separate. A 401 stops polling but leaves the displayed visit in place.
  let displayed;
  function stopUpdates() {
    const previous = current;
    current = undefined;
    closeUpdates(previous);
  }

  async function snapshot(visit, initial) {
    const started = clock.now();
    const result = await read(visit.id);
    const midpoint = (started + clock.now()) / 2;
    if (visit !== current) return;
    if (result.project.id !== visit.id) throw new Error('Unexpected board project');
    render(result, initial, midpoint);
  }

  async function start(id) {
    stopUpdates();
    const visit = { id };
    displayed = visit;
    current = visit;
    reset(id);
    for (let attempt = 0; current === visit; attempt++) {
      try {
        await snapshot(visit, true);
        break;
      } catch (error) {
        if (visit !== current || onError(error, id, true) === false) return;
        await retry(timers, visit, attempt);
        visit.cancelRetry = null;
      }
    }
    if (current !== visit) return;

    visit.scheduler = createRefresh({
      timers, clock, periodic,
      request: () => Promise.all([snapshot(visit, false), refreshRelated()]),
      onError: error => { if (visit === current) onError(error, id, false); },
    });
    await ready();
    if (current === visit) visit.stream = subscribe(() => current === visit);
  }

  return {
    start, stopUpdates,
    dispose() { displayed = undefined; stopUpdates(); },
    answer(send) {
      const visit = displayed;
      return answer(() => visit && displayed === visit, send);
    },
    get current() { return current; },
    schedule: () => current?.scheduler?.schedule(),
  };
}
