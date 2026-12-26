import { Component, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { SorobanTxService } from '../../core/services/soroban-tx.service';
import { WalletService } from '../../core/services/wallet.service';

@Component({
  selector: 'fl-insurer-vault',
  standalone: true,
  imports: [
    CommonModule,
    ReactiveFormsModule,
    MatCardModule,
    MatFormFieldModule,
    MatInputModule,
    MatSelectModule,
    MatButtonModule,
    MatIconModule,
    MatSnackBarModule,
  ],
  template: `
    <div class="page-container">
      <mat-card>
        <mat-card-header>
          <mat-icon mat-card-avatar>shield</mat-icon>
          <mat-card-title>Parametric Insurance Vault</mat-card-title>
          <mat-card-subtitle>
            Underwrite multi-currency policies (USDC, EURC, PYUSD, YLDS) directly on Soroban
          </mat-card-subtitle>
        </mat-card-header>

        <mat-card-content>
          <form [formGroup]="form" (ngSubmit)="createPolicy()">
            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Policy ID (64-char hex)</mat-label>
              <input matInput formControlName="policyIdHex" />
            </mat-form-field>

            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Shipment ID (64-char hex)</mat-label>
              <input matInput formControlName="shipmentIdHex" />
            </mat-form-field>

            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Beneficiary Stellar Address</mat-label>
              <input matInput formControlName="beneficiary" placeholder="G..." />
            </mat-form-field>

            <div class="row-2col">
              <mat-form-field appearance="outline">
                <mat-label>Asset</mat-label>
                <mat-select formControlName="assetCode">
                  <mat-option value="USDC">USDC (Testnet SAC)</mat-option>
                  <mat-option value="EURC">EURC (EU GDP)</mat-option>
                  <mat-option value="PYUSD">PYUSD</mat-option>
                  <mat-option value="YLDS">YLDS (Yield Treasury)</mat-option>
                </mat-select>
              </mat-form-field>

              <mat-form-field appearance="outline">
                <mat-label>Asset Contract ID (C...)</mat-label>
                <input matInput formControlName="assetContractId" />
              </mat-form-field>
            </div>

            <div class="row-2col">
              <mat-form-field appearance="outline">
                <mat-label>Premium (stroops)</mat-label>
                <input matInput type="number" formControlName="premiumStroops" />
              </mat-form-field>

              <mat-form-field appearance="outline">
                <mat-label>Payout (stroops)</mat-label>
                <input matInput type="number" formControlName="payoutStroops" />
              </mat-form-field>
            </div>

            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Min Breach Duration (seconds)</mat-label>
              <input matInput type="number" formControlName="minBreachSeconds" />
            </mat-form-field>

            <div class="actions">
              <button mat-raised-button color="primary" type="submit" [disabled]="form.invalid || submitting()">
                Sign &amp; Fund Policy on Soroban
              </button>
            </div>
          </form>

          @if (lastTxHash()) {
            <div class="result-box">
              <strong>Submitted Tx:</strong> {{ lastTxHash() }}
            </div>
          }
        </mat-card-content>
      </mat-card>
    </div>
  `,
  styles: [`
    .page-container { max-width: 720px; margin: 24px auto; padding: 0 16px; }
    .full-width { width: 100%; margin-top: 12px; }
    .row-2col { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; margin-top: 12px; }
    .actions { margin-top: 16px; }
    .result-box { margin-top: 16px; padding: 12px; border-radius: 8px; background: #e8f5e9; word-break: break-all; }
  `],
})
export class InsurerVaultComponent {
  private readonly fb = inject(FormBuilder);
  private readonly soroban = inject(SorobanTxService);
  private readonly snack = inject(MatSnackBar);
  readonly wallet = inject(WalletService);

  readonly submitting = signal(false);
  readonly lastTxHash = signal<string | null>(null);

  readonly form = this.fb.nonNullable.group({
    policyIdHex: [''.padEnd(64, '1'), [Validators.required, Validators.minLength(64)]],
    shipmentIdHex: [''.padEnd(64, '2'), [Validators.required, Validators.minLength(64)]],
    beneficiary: ['', Validators.required],
    assetCode: ['USDC', Validators.required],
    assetContractId: ['CBIELTK6YBZJU5UP2WWQEUCYKLPU6AUNZ2BQ4WWFEIE3USCIHMXQDAMA', Validators.required],
    premiumStroops: [10_000_000, [Validators.required, Validators.min(1)]],
    payoutStroops: [100_000_000, [Validators.required, Validators.min(1)]],
    minBreachSeconds: [1800, [Validators.required, Validators.min(1)]],
  });

  async createPolicy(): Promise<void> {
    if (this.form.invalid) return;
    this.submitting.set(true);
    try {
      const v = this.form.getRawValue();
      const res = await this.soroban.createPolicyOnChain(
        hexToBytes(v.policyIdHex),
        hexToBytes(v.shipmentIdHex),
        v.beneficiary,
        v.assetContractId,
        BigInt(v.premiumStroops),
        BigInt(v.payoutStroops),
        v.minBreachSeconds,
      );
      this.lastTxHash.set(res.hash);
      this.snack.open('Policy submitted to Soroban!', 'Close', { duration: 4000 });
    } catch (err: unknown) {
      this.snack.open(err instanceof Error ? err.message : 'Transaction failed', 'Close', {
        duration: 5000,
      });
    } finally {
      this.submitting.set(false);
    }
  }
}

function hexToBytes(hex: string): Uint8Array {
  const clean = hex.trim();
  const out = new Uint8Array(clean.length / 2);
  for (let i = 0; i < out.length; i++) {
    out[i] = parseInt(clean.slice(i * 2, i * 2 + 2), 16);
  }
  return out;
}
