import { Component, ElementRef, ViewChild, inject, input, output, signal } from '@angular/core';
import { AuthService } from '../auth/auth.service';
import { RouterLink } from '@angular/router';

@Component({
  selector: 'app-admin-navigation',
  imports: [RouterLink],
  templateUrl: './admin-navigation.component.html',
  styleUrl: './admin-page.component.css',
})
export class AdminNavigation {
  readonly auth = inject(AuthService);
  readonly disabled = input(false);
  readonly opened = output<void>();
  readonly records = output<'activity' | 'users'>();
  readonly createUser = output<void>();
  readonly isOpen = signal(false);
  readonly subscriptionsOpen = signal(false);
  readonly usersOpen = signal(false);
  @ViewChild('drawer') private drawer!: ElementRef<HTMLDialogElement>;

  open(): void {
    this.opened.emit();
    this.drawer.nativeElement.showModal();
    this.isOpen.set(true);
  }

  close(): void {
    if (this.drawer.nativeElement.open) this.drawer.nativeElement.close();
    this.isOpen.set(false);
  }

  backdrop(event: MouseEvent): void {
    if (event.target === this.drawer.nativeElement) this.close();
  }

  selectRecords(section: 'activity' | 'users'): void {
    this.close();
    this.records.emit(section);
  }

  addUser(): void {
    this.close();
    this.createUser.emit();
  }

  trapFocus(event: KeyboardEvent): void {
    if (event.key !== 'Tab') return;
    const drawer = this.drawer.nativeElement;
    const items = Array.from(
      drawer.querySelectorAll<HTMLElement>('a[href], button:not([disabled])'),
    );
    const first = items[0];
    const last = items[items.length - 1];
    if (event.shiftKey && drawer.ownerDocument.activeElement === first) {
      event.preventDefault();
      last?.focus();
    } else if (!event.shiftKey && drawer.ownerDocument.activeElement === last) {
      event.preventDefault();
      first?.focus();
    }
  }
}
