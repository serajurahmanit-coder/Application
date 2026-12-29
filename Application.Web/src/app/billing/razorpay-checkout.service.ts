import { DOCUMENT } from '@angular/common';
import { Injectable, inject } from '@angular/core';
export interface CheckoutOrder {
  orderId: string;
  keyId: string;
  amount: number;
  currency: string;
}
export interface CheckoutPayment {
  orderId: string;
  paymentId: string;
  signature: string;
}
interface GatewayResponse {
  razorpay_order_id: string;
  razorpay_payment_id: string;
  razorpay_signature: string;
}
interface GatewayInstance {
  open(): void;
  close?(): void;
  on(event: 'payment.failed', callback: () => void): void;
}
interface GatewayOptions {
  key: string;
  amount: number;
  currency: string;
  order_id: string;
  name: string;
  description: string;
  handler: (response: GatewayResponse) => void;
  modal: { ondismiss: () => void };
  theme: { color: string };
}
type GatewayConstructor = new (options: GatewayOptions) => GatewayInstance;
@Injectable({ providedIn: 'root' })
export class RazorpayCheckout {
  private readonly document = inject(DOCUMENT);
  private loading?: Promise<GatewayConstructor>;
  private load(): Promise<GatewayConstructor> {
    const window = this.document.defaultView as (Window & { Razorpay?: GatewayConstructor }) | null;
    if (!window) return Promise.reject(new Error('Checkout requires a browser.'));
    if (window.Razorpay) return Promise.resolve(window.Razorpay);
    if (!this.loading) {
      this.loading = new Promise<GatewayConstructor>((resolve, reject) => {
        const script = this.document.createElement('script');
        script.src = 'https://checkout.razorpay.com/v1/checkout.js';
        script.async = true;
        const timeout = setTimeout(() => fail(), 20000);
        const fail = () => {
          clearTimeout(timeout);
          script.remove();
          this.loading = undefined;
          reject(new Error('Unable to load Razorpay checkout. Please retry.'));
        };
        script.onerror = fail;
        script.onload = () => {
          clearTimeout(timeout);
          if (window.Razorpay) resolve(window.Razorpay);
          else fail();
        };
        this.document.head.appendChild(script);
      });
    }
    return this.loading;
  }
  async open(order: CheckoutOrder): Promise<CheckoutPayment> {
    if (!order.keyId.startsWith('rzp_test_'))
      throw new Error('Only Razorpay test-mode checkout is enabled in this workspace.');
    if (!order.orderId || !Number.isInteger(order.amount) || order.amount <= 0 || !order.currency)
      throw new Error('Invalid checkout order. Request a new quote.');
    const Razorpay = await this.load();
    return new Promise((resolve, reject) => {
      let completed = false;
      const checkout = new Razorpay({
        key: order.keyId,
        amount: order.amount,
        currency: order.currency,
        order_id: order.orderId,
        name: 'Workspace',
        description: 'Subscription · test mode',
        theme: { color: '#176043' },
        handler: (response) => {
          if (completed) return;
          completed = true;
          if (
            response.razorpay_order_id !== order.orderId ||
            !response.razorpay_payment_id ||
            !response.razorpay_signature
          ) {
            reject(new Error('Invalid payment response. Your subscription has not been changed.'));
            return;
          }
          resolve({
            orderId: response.razorpay_order_id,
            paymentId: response.razorpay_payment_id,
            signature: response.razorpay_signature,
          });
        },
        modal: {
          ondismiss: () => {
            if (!completed) {
              completed = true;
              reject(new Error('Checkout closed. Your subscription has not been changed.'));
            }
          },
        },
      });
      checkout.on('payment.failed', () => {
        if (!completed) {
          completed = true;
          checkout.close?.();
          reject(new Error('Payment failed. Your subscription has not been changed.'));
        }
      });
      checkout.open();
    });
  }
}
