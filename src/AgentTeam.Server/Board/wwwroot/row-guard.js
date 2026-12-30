// Guard positions, including a vacated last slot that another decision could take.
// Appending below unchanged rows leaves their buttons immediately usable.
export function createRowGuard(list) {
  const guardedUntil = [];
  const position = node => Array.from(list.children).indexOf(node);
  return {
    guardFrom(node) {
      const until = performance.now() + 1000;
      for (let i = position(node); i < list.children.length; i++) guardedUntil[i] = until;
    },
    moved: node => performance.now() < guardedUntil[position(node)],
    reset() { guardedUntil.length = 0; },
  };
}
