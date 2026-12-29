import { Injectable, signal } from '@angular/core';

export type ToastKind = 'success' | 'error' | 'info' | 'warning';

export interface Toast {
  id: number;
  kind: ToastKind;
  text: string;
}

@Injectable({ providedIn: 'root' })
export class ToastService {
  private nextId = 1;
  readonly toasts = signal<Toast[]>([]);

  success(text: string): void {
    this.show('success', text, 5000);
  }

  info(text: string): void {
    this.show('info', text, 5000);
  }

  warning(text: string): void {
    this.show('warning', text, 7000);
  }

  error(text: string): void {
    this.show('error', text, 8000);
  }

  dismiss(id: number): void {
    this.toasts.update((items) => items.filter((toast) => toast.id !== id));
  }

  private show(kind: ToastKind, text: string, durationMs: number): void {
    if (!text) return;
    const id = this.nextId++;
    this.toasts.update((items) => [...items.slice(-3), { id, kind, text }]);
    setTimeout(() => this.dismiss(id), durationMs);
  }
}
