// One periodic poll per project, with throttled updates between polls after relevant events.
export const EVERY_MS = 5000;
const THROTTLE_MS = 1000;

export function createRefresh({ timers, clock, request, periodic, onError }) {
  let last = clock.now();
  let pending = null;
  let active = null;
  let disposed = false;

  function refresh() {
    if (disposed || active) return active;
    last = clock.now();
    active = Promise.resolve().then(() => {
      if (!disposed) return request();
    }).finally(() => { active = null; });
    return active;
  }

  function schedule() {
    if (disposed || pending !== null) return;
    pending = timers.setTimeout(() => {
      pending = null;
      if (!disposed) refresh().catch(onError);
    }, Math.max(0, THROTTLE_MS - (clock.now() - last)));
  }

  const interval = timers.setInterval(() => {
    if (disposed) return;
    periodic();
    refresh().catch(onError);
  }, EVERY_MS);

  function dispose() {
    disposed = true;
    timers.clearInterval(interval);
    if (pending !== null) timers.clearTimeout(pending);
  }

  return { refresh, schedule, dispose };
}
