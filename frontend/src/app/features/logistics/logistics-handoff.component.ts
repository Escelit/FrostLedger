import { Component, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { ApiService, ShipmentDetail } from '../../core/services/api.service';
import { SorobanTxService } from '../../core/services/soroban-tx.service';
import { WalletService } from '../../core/services/wallet.service';

@Component({
  selector: 'fl-logistics-handoff',
  standalone: true,
  imports: [
    CommonModule,
    ReactiveFormsModule,
    MatCardModule,
    MatFormFieldModule,
    MatInputModule,
    MatButtonModule,
    MatIconModule,
    MatSnackBarModule,
  ],
  template: `
    <div class="page-container">
      <mat-card>
        <mat-card-header>
          <mat-icon mat-card-avatar>swap_horiz</mat-icon>
          <mat-card-title>Custody Handoff &amp; Shipment Lookup</mat-card-title>
          <mat-card-subtitle>
            Inspect live custody state on CustodyLedger &amp; ShipmentRegistry
          </mat-card-subtitle>
        </mat-card-header>

        <mat-card-content>
          <form [formGroup]="form" (ngSubmit)="lookup()">
            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Shipment ID</mat-label>
              <input matInput formControlName="shipmentId" placeholder="e.g. BATCH-2026-VAX-001" />
            </mat-form-field>

            <div class="actions">
              <button mat-raised-button color="primary" type="submit" [disabled]="form.invalid || loading()">
                Lookup Shipment
              </button>
              <button mat-stroked-button type="button" (click)="connectWallet()">
                {{ wallet.isConnected() ? wallet.shortAddress() : 'Connect Wallet' }}
              </button>
              <button mat-stroked-button color="accent" type="button"
                      [disabled]="!wallet.isConnected() || form.invalid || loading()"
                      (click)="acceptHandoffOnChain()">
                Sign Handoff (Soroban)
              </button>
            </div>
          </form>

          @if (shipment()) {
            <div class="result-box">
              <p><strong>Status:</strong> {{ shipment()!.status }}</p>
              <p><strong>Current Custodian:</strong> {{ shipment()!.currentCustodian }}</p>
              <p><strong>Breach Count:</strong> {{ shipment()!.breachCount }}</p>
            </div>
          }
        </mat-card-content>
      </mat-card>
    </div>
  `,
  styles: [`
    .page-container { max-width: 680px; margin: 24px auto; padding: 0 16px; }
    .full-width { width: 100%; margin-top: 16px; }
    .actions { display: flex; gap: 12px; margin-top: 12px; }
    .result-box { margin-top: 20px; padding: 12px; border-radius: 8px; background: #f5f5f5; }
  `],
})
export class LogisticsHandoffComponent {
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(ApiService);
  private readonly soroban = inject(SorobanTxService);
  private readonly snack = inject(MatSnackBar);
  readonly wallet = inject(WalletService);

  readonly loading = signal(false);
  readonly shipment = signal<ShipmentDetail | null>(null);

  readonly form = this.fb.nonNullable.group({
    shipmentId: ['', Validators.required],
  });

  async connectWallet(): Promise<void> {
    try {
      await this.wallet.connect();
    } catch (err: unknown) {
      this.snack.open(err instanceof Error ? err.message : 'Wallet error', 'Close', { duration: 4000 });
    }
  }

  lookup(): void {
    if (this.form.invalid) return;
    this.loading.set(true);
    this.api.getShipment(this.form.getRawValue().shipmentId).subscribe({
      next: detail => {
        this.shipment.set(detail);
        this.loading.set(false);
      },
      error: () => {
        this.loading.set(false);
        this.snack.open('Shipment not found', 'Close', { duration: 3000 });
      },
    });
  }

  async acceptHandoffOnChain(): Promise<void> {
    if (this.form.invalid) return;
    this.loading.set(true);
    try {
      const raw = new TextEncoder().encode(this.form.getRawValue().shipmentId);
      const padded = new Uint8Array(32);
      padded.set(raw.slice(0, 32));
      const res = await this.soroban.acceptHandoffOnChain(padded);
      this.snack.open(`Handoff signed on Soroban: ${res.hash}`, 'Close', { duration: 5000 });
    } catch (err: unknown) {
      this.snack.open(err instanceof Error ? err.message : 'Handoff failed', 'Close', { duration: 4000 });
    } finally {
      this.loading.set(false);
    }
  }
}
