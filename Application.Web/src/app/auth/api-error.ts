import { HttpErrorResponse } from '@angular/common/http';

export function apiError(error: unknown): string {
  if (!(error instanceof HttpErrorResponse)) {
    return error instanceof Error ? error.message : 'Something went wrong. Please try again.';
  }
  if (error.status === 0 || error.status === 502 || error.status === 504) {
    return 'Unable to reach the server. Check that the Identity and Core APIs are running, then try again.';
  }
  if (error.status === 429) return 'Too many attempts. Please wait a minute and try again.';
  if (error.status >= 500)
    return 'The server could not complete your request. Please try again later.';
  const body: unknown = error.error;
  if (
    typeof body === 'object' &&
    body !== null &&
    'title' in body &&
    typeof body.title === 'string'
  ) {
    return body.title;
  }
  return 'Your request could not be completed. Please check your details and try again.';
}
