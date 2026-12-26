import { Component, inject } from '@angular/core';
import { RouterOutlet, RouterLink, RouterLinkActive } from '@angular/router';
import { MatToolbarModule } from '@angular/material/toolbar';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { WalletService } from './core/services/wallet.service';

@Component({
  selector: 'fl-root',
  standalone: true,
  imports: [
    RouterOutlet,
    RouterLink,
    RouterLinkActive,
    MatToolbarModule,
    MatButtonModule,
    MatIconModule,
    MatSnackBarModule,
  ],
  template: `
    <mat-toolbar color="primary" class="nav-bar">
      <span class="brand">FrostLedger</span>
      <nav class="nav-links">
        <a mat-button routerLink="/manufacturer" routerLinkActive="active">Manufacturer</a>
        <a mat-button routerLink="/logistics" routerLinkActive="active">Logistics</a>
        <a mat-button routerLink="/insurer" routerLinkActive="active">Insurer</a>
        <a mat-button routerLink="/regulator" routerLinkActive="active">Regulator</a>
      </nav>
      <span class="spacer"></span>
      <button mat-stroked-button class="wallet-btn" (click)="toggleWallet()">
        <mat-icon>account_balance_wallet</mat-icon>
        {{ wallet.isConnected() ? wallet.shortAddress() + ' (' + wallet.walletProvider() + ')' : 'Connect Wallet' }}
      </button>
    </mat-toolbar>
    <main>
      <router-outlet />
    </main>
  `,
  styles: [`
    .nav-bar { gap: 12px; }
    .brand { font-weight: 700; letter-spacing: 0.5px; margin-right: 16px; }
    .nav-links { display: flex; gap: 4px; }
    .nav-links a.active { background: rgba(255,255,255,0.16); }
    .spacer { flex: 1 1 auto; }
    .wallet-btn { color: #fff; border-color: rgba(255,255,255,0.5); }
  `],
})
export class AppComponent {
  readonly wallet = inject(WalletService);
  private readonly snack = inject(MatSnackBar);

  async toggleWallet(): Promise<void> {
    if (this.wallet.isConnected()) {
      this.wallet.disconnect();
      return;
    }
    try {
      await this.wallet.connect();
    } catch (err: unknown) {
      this.snack.open(err instanceof Error ? err.message : 'Wallet connection failed', 'Close', {
        duration: 4000,
      });
    }
  }
}
