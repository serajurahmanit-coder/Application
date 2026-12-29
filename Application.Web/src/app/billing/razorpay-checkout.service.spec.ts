import { TestBed } from '@angular/core/testing';
import { CheckoutOrder, RazorpayCheckout } from './razorpay-checkout.service';
const order: CheckoutOrder = {
  orderId: 'order_test',
  keyId: 'rzp_test_public',
  amount: 90000,
  currency: 'INR',
};
describe('Razorpay test checkout', () => {
  afterEach(() => {
    delete (window as unknown as { Razorpay?: unknown }).Razorpay;
  });
  function mock(action: 'success' | 'mismatch' | 'dismiss' | 'failure'): void {
    (window as unknown as { Razorpay: unknown }).Razorpay = class {
      constructor(
        private readonly options: {
          handler: (r: unknown) => void;
          modal: { ondismiss: () => void };
        },
      ) {}
      failed?: () => void;
      on(_: string, callback: () => void): void {
        this.failed = callback;
      }
      open(): void {
        if (action === 'dismiss') this.options.modal.ondismiss();
        else if (action === 'failure') this.failed?.();
        else
          this.options.handler({
            razorpay_order_id: action === 'mismatch' ? 'other-order' : 'order_test',
            razorpay_payment_id: 'pay_test',
            razorpay_signature: 'signature',
          });
      }
    };
  }
  it('returns provider references for API verification, not a subscription success', async () => {
    mock('success');
    const response = await TestBed.inject(RazorpayCheckout).open(order);
    expect(response).toEqual({
      orderId: 'order_test',
      paymentId: 'pay_test',
      signature: 'signature',
    });
    expect(response).not.toHaveProperty('status');
  });
  it('rejects a live key without opening checkout', async () => {
    mock('success');
    await expect(
      TestBed.inject(RazorpayCheckout).open({ ...order, keyId: 'rzp_live_public' }),
    ).rejects.toThrow('Only Razorpay test-mode');
  });
  it('rejects a response belonging to another order', async () => {
    mock('mismatch');
    await expect(TestBed.inject(RazorpayCheckout).open(order)).rejects.toThrow(
      'Invalid payment response',
    );
  });
  it.each(['dismiss', 'failure'] as const)('does not report success on %s', async (action) => {
    mock(action);
    await expect(TestBed.inject(RazorpayCheckout).open(order)).rejects.toThrow(
      'Your subscription has not been changed',
    );
  });
});
