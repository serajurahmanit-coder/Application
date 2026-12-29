import { Component, ElementRef, effect, inject, viewChild } from '@angular/core';
import { ToastKind, ToastService } from './toast.service';

const titles: Record<ToastKind, string> = {
  success: 'Success',
  error: 'Error',
  info: 'Info',
  warning: 'Warning',
};

@Component({
  selector: 'app-toast-host',
  template: `
    <div #host class="toast-host" popover="manual" aria-live="polite">
      @for (toast of toasts.toasts(); track toast.id) {
        <div
          [class]="'toast toast-' + toast.kind"
          [attr.role]="toast.kind === 'error' || toast.kind === 'warning' ? 'alert' : 'status'"
        >
          <span class="toast-icon" aria-hidden="true">
            @switch (toast.kind) {
              @case ('success') {
                <svg viewBox="0 0 24 24"><path d="M6 12.5l4 4 8-9" /></svg>
              }
              @case ('error') {
                <svg viewBox="0 0 24 24"><path d="M7 7l10 10M17 7L7 17" /></svg>
              }
              @case ('warning') {
                <svg viewBox="0 0 24 24"><path d="M12 6v8M12 18v.01" /></svg>
              }
              @default {
                <svg viewBox="0 0 24 24"><path d="M12 11v6M12 7v.01" /></svg>
              }
            }
          </span>
          <span class="toast-body">
            <strong class="toast-title">{{ title(toast.kind) }}</strong>
            <span class="toast-text">{{ toast.text }}</span>
          </span>
          <button
            type="button"
            class="toast-close"
            aria-label="Dismiss notification"
            (click)="toasts.dismiss(toast.id)"
          >
            ×
          </button>
        </div>
      }
    </div>
  `,
  styles: `
    .toast-host {
      position: fixed;
      inset: auto 1.25rem 1.25rem auto;
      margin: 0;
      padding: 0;
      border: 0;
      background: transparent;
      overflow: visible;
      z-index: 2147483647;
      display: flex;
      flex-direction: column;
      gap: 0.6rem;
      width: min(24rem, calc(100vw - 2.5rem));
      pointer-events: none;
    }
    .toast {
      --accent: #3b82c4;
      pointer-events: auto;
      display: flex;
      align-items: flex-start;
      gap: 0.8rem;
      padding: 0.9rem 0.9rem 0.9rem 1rem;
      border-radius: 14px;
      border-left: 5px solid var(--accent);
      background: #fff;
      color: #172e2c;
      box-shadow:
        0 18px 40px rgba(16, 62, 52, 0.2),
        0 2px 6px rgba(16, 62, 52, 0.1);
      animation: toast-in 0.22s ease-out;
    }
    .toast-success {
      --accent: #2e9e5b;
    }
    .toast-error {
      --accent: #d9433a;
    }
    .toast-info {
      --accent: #3b82c4;
    }
    .toast-warning {
      --accent: #e8a317;
    }
    .toast-icon {
      flex: none;
      display: grid;
      place-items: center;
      width: 1.75rem;
      height: 1.75rem;
      border-radius: 50%;
      background: var(--accent);
    }
    .toast-icon svg {
      width: 1.1rem;
      height: 1.1rem;
      fill: none;
      stroke: #fff;
      stroke-width: 2.6;
      stroke-linecap: round;
      stroke-linejoin: round;
    }
    .toast-body {
      flex: 1;
      display: flex;
      flex-direction: column;
      gap: 0.15rem;
      min-width: 0;
    }
    .toast-title {
      font-size: 0.95rem;
      font-weight: 700;
    }
    .toast-text {
      font-size: 0.85rem;
      line-height: 1.4;
      color: #4d625e;
      white-space: pre-line;
      overflow-wrap: anywhere;
    }
    @keyframes toast-in {
      from {
        opacity: 0;
        transform: translateX(24px);
      }
    }
    @media (prefers-reduced-motion: reduce) {
      .toast {
        animation: none;
      }
    }
    .toast-close {
      border: 0;
      background: transparent;
      color: #7a8c88;
      font-size: 1.25rem;
      line-height: 1;
      cursor: pointer;
      padding: 0 0.25rem;
    }
  `,
})
export class ToastHost {
  protected readonly toasts = inject(ToastService);
  private readonly host = viewChild.required<ElementRef<HTMLElement>>('host');

  protected title(kind: ToastKind): string {
    return titles[kind];
  }

  constructor() {
    effect(() => {
      const count = this.toasts.toasts().length;
      const element = this.host().nativeElement;
      if (typeof element.showPopover !== 'function') return;
      // Re-open so the toast layer sits above any modal dialog opened earlier.
      if (element.matches(':popover-open')) element.hidePopover();
      if (count > 0) element.showPopover();
    });
  }
}
