import { FormControl } from '@angular/forms';
import { normalizePersonalNames, personalNameValidator, userDisplayName } from './personal-names';

describe('Personal names', () => {
  for (const value of [
    'A',
    'Mary Jane',
    "O'Neill",
    'Jean-Luc',
    'Jos\u00e9',
    'Jose\u0301',
    '\u0906\u0930\u0935',
    '\u674e',
    'D\u2019Arcy',
  ]) {
    it(`accepts a culturally inclusive name: ${value}`, () => {
      expect(personalNameValidator(true)(new FormControl(value, { nonNullable: true }))).toBeNull();
    });
  }
  for (const value of [
    '',
    '   ',
    'Alex2',
    'Alex\nSmith',
    '-Alex',
    'Alex-',
    '<Alex>',
    'A_B',
    '\u0301',
    'A'.repeat(101),
  ]) {
    it(`rejects invalid required names: ${JSON.stringify(value)}`, () => {
      expect(
        personalNameValidator(true)(new FormControl(value, { nonNullable: true })),
      ).not.toBeNull();
    });
  }
  it('accepts 100 letters and an empty optional middle name', () => {
    expect(
      personalNameValidator(true)(new FormControl('A'.repeat(100), { nonNullable: true })),
    ).toBeNull();
    expect(personalNameValidator(false)(new FormControl('  ', { nonNullable: true }))).toBeNull();
  });
  it('trims and NFC-normalizes submitted names and nulls optional whitespace', () => {
    expect(
      normalizePersonalNames({
        firstName: ' Jose\u0301 ',
        middleName: ' ',
        lastName: ' O\u2019Neill ',
      }),
    ).toEqual({ firstName: 'Jos\u00e9', middleName: null, lastName: 'O\u2019Neill' });
  });
  it('shows full names without extra spaces and preserves legacy identification', () => {
    expect(
      userDisplayName({
        userId: 'auto-id',
        firstName: 'Alex',
        middleName: 'Jay',
        lastName: 'Smith',
      }),
    ).toBe('Alex Jay Smith');
    expect(
      userDisplayName({
        userId: 'auto-id',
        firstName: 'Alex',
        middleName: null,
        lastName: 'Smith',
      }),
    ).toBe('Alex Smith');
    expect(userDisplayName({ userId: 'legacy-id' })).toBe('legacy-id');
  });
});
