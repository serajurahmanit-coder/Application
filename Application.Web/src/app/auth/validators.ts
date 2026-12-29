import { AbstractControl, ValidationErrors, Validators } from '@angular/forms';

// Mirrors the Identity API rules so users get immediate feedback.
export const emailValidators = [
  Validators.required,
  Validators.maxLength(100),
  Validators.pattern(/^\s*[^\s@<>()",;]+@[^\s@<>()",;]+\.[^\s@<>()",;]+\s*$/),
];

export function normalizeMobileNumber(value: string): string {
  return value.replace(/[\s()-]/g, '');
}

export function mobileNumberValidator(control: AbstractControl<string>): ValidationErrors | null {
  return /^\+?[1-9][0-9]{9,14}$/.test(normalizeMobileNumber(control.value ?? ''))
    ? null
    : { mobileNumber: true };
}
