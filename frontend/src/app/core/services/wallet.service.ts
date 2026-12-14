import { Injectable, signal, computed } from '@angular/core';

declare const window: Window & {
  freighter?: {
    getPublicKey(): Promise<string>;
    signTransaction(xdr: string, opts: { network: string; networkPassphrase: string }): Promise<string>;
    isConnected(): Promise<boolean>;
  };
};

/**
 * Freighter wallet integration.
 *
 * Uses Angular 20 signals for reactive wallet state.
 * Components inject this service and read publicKey() / isConnected()
 * directly in templates without subscribing to Observables.
 */
@Injectable({ providedIn: 'root' })
export class WalletService {
  // ── State ─────────────────────────────────────────────────────────────────

  readonly publicKey = signal<string | null>(null);
  readonly isConnected = computed(() => this.publicKey() !== null);
  readonly shortAddress = computed(() => {
    const pk = this.publicKey();
    if (!pk) return null;
    return `${pk.slice(0, 6)}…${pk.slice(-6)}`;
  });

  // ── Actions ───────────────────────────────────────────────────────────────

  async connect(): Promise<void> {
    if (!window.freighter) {
      throw new Error(
        'Freighter wallet not found. Install the Freighter browser extension.'
      );
    }

    const connected = await window.freighter.isConnected();
    if (!connected) {
      throw new Error('Freighter is not connected. Open the extension and unlock it.');
    }

    const pk = await window.freighter.getPublicKey();
    this.publicKey.set(pk);
  }

  disconnect(): void {
    this.publicKey.set(null);
  }

  async signTransaction(xdr: string): Promise<string> {
    if (!window.freighter) throw new Error('Freighter not available');
    if (!this.isConnected()) throw new Error('Wallet not connected');

    return window.freighter.signTransaction(xdr, {
      network: 'TESTNET',
      networkPassphrase: 'Test SDF Network ; September 2015',
    });
  }
}
