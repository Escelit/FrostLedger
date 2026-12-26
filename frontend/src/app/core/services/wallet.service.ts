import { Injectable, signal, computed } from '@angular/core';

export type WalletProviderKind = 'varial' | 'freighter' | 'metamask';

interface StellarWalletProvider {
  getPublicKey(): Promise<string>;
  signTransaction(xdr: string, opts: { network: string; networkPassphrase: string }): Promise<string>;
  isConnected(): Promise<boolean>;
}

declare const window: Window & {
  varial?: StellarWalletProvider;
  freighter?: StellarWalletProvider;
  ethereum?: {
    isMetaMask?: boolean;
    request(args: { method: string; params?: unknown }): Promise<unknown>;
  };
};

/**
 * Multi-wallet integration supporting Varial (formerly Freighter),
 * legacy Freighter, and MetaMask Stellar support.
 */
@Injectable({ providedIn: 'root' })
export class WalletService {
  readonly publicKey = signal<string | null>(null);
  readonly walletProvider = signal<WalletProviderKind | null>(null);
  readonly isConnected = computed(() => this.publicKey() !== null);
  readonly shortAddress = computed(() => {
    const pk = this.publicKey();
    if (!pk) return null;
    return `${pk.slice(0, 6)}…${pk.slice(-6)}`;
  });

  availableProviders(): WalletProviderKind[] {
    const providers: WalletProviderKind[] = [];
    if (window.varial) providers.push('varial');
    if (window.freighter) providers.push('freighter');
    if (window.ethereum?.isMetaMask) providers.push('metamask');
    return providers;
  }

  async connect(preferred?: WalletProviderKind): Promise<void> {
    const providerKind = preferred ?? this.detectDefaultProvider();
    if (!providerKind) {
      throw new Error(
        'No Stellar wallet found. Install Varial (Freighter) or MetaMask with Stellar support.'
      );
    }

    if (providerKind === 'metamask') {
      const accounts = (await window.ethereum!.request({
        method: 'stellar_requestAccounts',
      })) as string[];
      if (!accounts || accounts.length === 0) {
        throw new Error('MetaMask did not return a Stellar account.');
      }
      this.publicKey.set(accounts[0]);
      this.walletProvider.set('metamask');
      return;
    }

    const provider = providerKind === 'varial' ? window.varial : window.freighter;
    if (!provider) {
      throw new Error(`${providerKind} wallet extension not found.`);
    }

    const connected = await provider.isConnected();
    if (!connected) {
      throw new Error(`Please unlock your ${providerKind} wallet extension.`);
    }

    const pk = await provider.getPublicKey();
    this.publicKey.set(pk);
    this.walletProvider.set(providerKind);
  }

  disconnect(): void {
    this.publicKey.set(null);
    this.walletProvider.set(null);
  }

  async signTransaction(xdr: string): Promise<string> {
    if (!this.isConnected()) throw new Error('Wallet not connected');

    const kind = this.walletProvider();
    if (kind === 'metamask' && window.ethereum) {
      return (await window.ethereum.request({
        method: 'stellar_signTransaction',
        params: { xdr, networkPassphrase: 'Test SDF Network ; September 2015' },
      })) as string;
    }

    const provider = kind === 'varial' ? window.varial : window.freighter;
    if (!provider) throw new Error('Active Stellar wallet provider not available');

    return provider.signTransaction(xdr, {
      network: 'TESTNET',
      networkPassphrase: 'Test SDF Network ; September 2015',
    });
  }

  private detectDefaultProvider(): WalletProviderKind | null {
    if (window.varial) return 'varial';
    if (window.freighter) return 'freighter';
    if (window.ethereum?.isMetaMask) return 'metamask';
    return null;
  }
}
