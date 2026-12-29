export function positionActionPopover(
  event: MouseEvent,
  popover: HTMLElement,
  height: number,
): void {
  const trigger = event.currentTarget;
  if (!(trigger instanceof HTMLElement)) return;
  const bounds = trigger.getBoundingClientRect();
  const width = Math.min(208, window.innerWidth - 16);
  popover.style.width = `${width}px`;
  popover.style.left = `${Math.max(8, Math.min(bounds.right - width, window.innerWidth - width - 8))}px`;
  popover.style.top = `${Math.max(8, Math.min(bounds.bottom + 6, window.innerHeight - height))}px`;
}
