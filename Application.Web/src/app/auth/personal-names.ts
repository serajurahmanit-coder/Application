import { AbstractControl, FormControl, ValidationErrors } from '@angular/forms';

export interface PersonalNames {
  firstName?: string | null;
  middleName?: string | null;
  lastName?: string | null;
}

export const personalNameFields = [
  { key: 'firstName', label: 'First name', autocomplete: 'given-name', required: true },
  {
    key: 'middleName',
    label: 'Middle name (optional)',
    autocomplete: 'additional-name',
    required: false,
  },
  { key: 'lastName', label: 'Last name', autocomplete: 'family-name', required: true },
] as const;

export const personalNameHelp =
  'Use 1-100 characters: letters, spaces, apostrophes or hyphens. Start and end with a letter; no numbers.';

export function normalizePersonalName(value: string): string {
  return value.trim().normalize('NFC');
}

export function personalNameValidator(required: boolean) {
  return (control: AbstractControl<string>): ValidationErrors | null => {
    const value = normalizePersonalName(control.value ?? '');
    if (!value) return required ? { required: true } : null;
    return value.length <= 100 &&
      /\p{L}/u.test(value) &&
      /^[\p{L}\p{M}](?:[\p{L}\p{M} '\u2019-]*[\p{L}\p{M}])?$/u.test(value)
      ? null
      : { personalName: true };
  };
}

export function personalNameControls(names?: PersonalNames | null) {
  return {
    firstName: new FormControl(names?.firstName ?? '', {
      nonNullable: true,
      validators: [personalNameValidator(true)],
    }),
    middleName: new FormControl(names?.middleName ?? '', {
      nonNullable: true,
      validators: [personalNameValidator(false)],
    }),
    lastName: new FormControl(names?.lastName ?? '', {
      nonNullable: true,
      validators: [personalNameValidator(true)],
    }),
  };
}

export function normalizePersonalNames(names: {
  firstName: string;
  middleName: string;
  lastName: string;
}) {
  return {
    firstName: normalizePersonalName(names.firstName),
    middleName: normalizePersonalName(names.middleName) || null,
    lastName: normalizePersonalName(names.lastName),
  };
}

export function userDisplayName(user?: (PersonalNames & { userId: string }) | null): string {
  return (
    [user?.firstName, user?.middleName, user?.lastName].filter(Boolean).join(' ') ||
    user?.userId ||
    ''
  );
}
