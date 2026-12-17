// Imprint editor — what the post's "Go live" box says right now.
//
// A datetime-local reports its value only once it holds a whole date AND time; until then the value is ""
// and validity.badInput is true. Firefox's picker sets the date alone, so the box can show tomorrow while its
// value is empty. The decision buttons (Approve, Send for review, Publish) read the box through this before
// they act, so they act on what the person sees, and an incomplete entry stops them (incident 2026-12-17).

/**
 * @param {HTMLInputElement} el
 * @returns {{ value: string, incomplete: boolean }}
 */
export function read(el) {
  if (!el) {
    return { value: '', incomplete: false };
  }

  return { value: el.value || '', incomplete: !!(el.validity && el.validity.badInput) };
}
