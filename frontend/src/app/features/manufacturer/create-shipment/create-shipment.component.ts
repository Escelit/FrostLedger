import {
  Component, inject, signal
} from '@angular/core';
import {
  FormBuilder, Validators, ReactiveFormsModule
} from '@angular/forms';
import { Router } from '@angular/router';
import { CommonModule } from '@angular/common';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatIconModule } from '@angular/material/icon';
import { ApiService } from '../../../core/services/api.service';
import { WalletService } from '../../../core/services/wallet.service';

/**
 * Manufacturer dashboard — create a new shipment.
 *
 * The form collects shipment metadata and temperature bounds.
 * On submit, the backend creates the shipment on-chain via
 * ShipmentRegistry.create_shipment and returns a transaction hash.
 * The component then generates a QR code for the shipment label.
 */
@Component({
  selector: 'fl-create-shipment',
  standalone: true,
  imports: [
    CommonModule,
    ReactiveFormsModule,
    MatCardModule,
    MatFormFieldModule,
    MatInputModule,
    MatButtonModule,
    MatProgressBarModule,
    MatSnackBarModule,
    MatIconModule,
  ],
  template: `
    <div class="page-container">
      <mat-card>
        <mat-card-header>
          <mat-icon mat-card-avatar>local_shipping</mat-icon>
          <mat-card-title>Register New Shipment</mat-card-title>
          <mat-card-subtitle>
            Creates an on-chain record in ShipmentRegistry
          </mat-card-subtitle>
        </mat-card-header>

        @if (submitting()) {
          <mat-progress-bar mode="indeterminate" />
        }

        <mat-card-content>
          <form [formGroup]="form" (ngSubmit)="onSubmit()">

            <!-- Shipment ID -->
            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Shipment ID</mat-label>
              <input matInput formControlName="shipmentId"
                     placeholder="e.g. BATCH-2026-VAX-001" />
              <mat-hint>Must be globally unique</mat-hint>
              @if (form.get('shipmentId')?.invalid && form.get('shipmentId')?.touched) {
                <mat-error>Required</mat-error>
              }
            </mat-form-field>

            <!-- Product hash -->
            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Product Batch Hash (SHA-256)</mat-label>
              <input matInput formControlName="productHash"
                     placeholder="64-character hex string" />
              <mat-hint>SHA-256 of the product batch manifest document</mat-hint>
              @if (form.get('productHash')?.hasError('pattern')) {
                <mat-error>Must be a 64-character hex string</mat-error>
              }
            </mat-form-field>

            <!-- Temperature bounds -->
            <div class="row-2col">
              <mat-form-field appearance="outline">
                <mat-label>Min Temperature (°C)</mat-label>
                <input matInput type="number" formControlName="tempMinCelsius" />
                <mat-hint>e.g. 2 for vaccines</mat-hint>
              </mat-form-field>

              <mat-form-field appearance="outline">
                <mat-label>Max Temperature (°C)</mat-label>
                <input matInput type="number" formControlName="tempMaxCelsius" />
                <mat-hint>e.g. 8 for vaccines</mat-hint>
              </mat-form-field>
            </div>

            <!-- Humidity -->
            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Max Humidity (%)</mat-label>
              <input matInput type="number" formControlName="humidityMaxPercent"
                     min="0" max="100" />
            </mat-form-field>

            <!-- Submit -->
            <div class="form-actions">
              <button mat-raised-button color="primary" type="submit"
                      [disabled]="form.invalid || submitting()">
                <mat-icon>rocket_launch</mat-icon>
                Register On-Chain
              </button>
            </div>

          </form>
        </mat-card-content>
      </mat-card>

      <!-- Success panel with QR code -->
      @if (createdShipmentId()) {
        <mat-card class="success-card">
          <mat-card-header>
            <mat-icon mat-card-avatar color="primary">check_circle</mat-icon>
            <mat-card-title>Shipment Registered</mat-card-title>
            <mat-card-subtitle>Transaction: {{ txHash() }}</mat-card-subtitle>
          </mat-card-header>
          <mat-card-content>
            <p>Scan the QR code below to access the condition passport:</p>
            <canvas id="qr-canvas" class="qr-canvas"></canvas>
            <p class="shipment-id-text">{{ createdShipmentId() }}</p>
          </mat-card-content>
          <mat-card-actions>
            <button mat-button (click)="downloadQr()">
              <mat-icon>download</mat-icon> Download QR
            </button>
            <button mat-button color="primary"
                    (click)="viewPassport()">
              <mat-icon>open_in_new</mat-icon> View Passport
            </button>
          </mat-card-actions>
        </mat-card>
      }
    </div>
  `,
  styles: [`
    .page-container { max-width: 640px; margin: 2rem auto; padding: 0 1rem; display: flex; flex-direction: column; gap: 1.5rem; }
    .full-width { width: 100%; margin-bottom: 1rem; }
    .row-2col { display: grid; grid-template-columns: 1fr 1fr; gap: 1rem; margin-bottom: 1rem; }
    .form-actions { display: flex; justify-content: flex-end; padding-top: 0.5rem; }
    .success-card { border-top: 4px solid #2e7d32; }
    .qr-canvas { display: block; margin: 1rem auto; border: 1px solid #e0e0e0; border-radius: 8px; }
    .shipment-id-text { text-align: center; font-family: monospace; font-size: 0.85rem; color: #666; }
  `],
})
export class CreateShipmentComponent {
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(ApiService);
  private readonly wallet = inject(WalletService);
  private readonly router = inject(Router);
  private readonly snack = inject(MatSnackBar);

  readonly submitting = signal(false);
  readonly createdShipmentId = signal<string | null>(null);
  readonly txHash = signal<string | null>(null);

  readonly form = this.fb.group({
    shipmentId: ['', [Validators.required, Validators.minLength(4)]],
    productHash: ['', [Validators.required, Validators.pattern(/^[0-9a-fA-F]{64}$/)]],
    tempMinCelsius: [2, [Validators.required]],
    tempMaxCelsius: [8, [Validators.required]],
    humidityMaxPercent: [85, [Validators.required, Validators.min(0), Validators.max(100)]],
  });

  onSubmit(): void {
    if (this.form.invalid) return;

    const v = this.form.getRawValue();
    this.submitting.set(true);

    this.api.createShipment({
      shipmentId: v.shipmentId!,
      productHash: v.productHash!,
      manufacturerAddress: this.wallet.publicKey() ?? '',
      tempMinCelsius: v.tempMinCelsius!,
      tempMaxCelsius: v.tempMaxCelsius!,
      humidityMaxPercent: v.humidityMaxPercent!,
    }).subscribe({
      next: (res) => {
        this.submitting.set(false);
        this.createdShipmentId.set(res.shipmentId);
        this.txHash.set(res.transactionHash);
        this.generateQrCode(res.shipmentId);
        this.snack.open('Shipment registered on-chain', 'OK', { duration: 4000 });
      },
      error: (err) => {
        this.submitting.set(false);
        this.snack.open(err.error?.message ?? 'Registration failed', 'Dismiss', { duration: 6000 });
      },
    });
  }

  private generateQrCode(shipmentId: string): void {
    const url = `${window.location.origin}/passport/${shipmentId}`;
    // QRCode library loaded at runtime; dynamic import keeps bundle lean
    import('qrcode').then(QRCode => {
      const canvas = document.getElementById('qr-canvas') as HTMLCanvasElement;
      if (canvas) QRCode.toCanvas(canvas, url, { width: 240 });
    });
  }

  downloadQr(): void {
    const canvas = document.getElementById('qr-canvas') as HTMLCanvasElement;
    if (!canvas) return;
    const a = document.createElement('a');
    a.download = `frostledger-qr-${this.createdShipmentId()}.png`;
    a.href = canvas.toDataURL();
    a.click();
  }

  viewPassport(): void {
    this.router.navigate(['/passport', this.createdShipmentId()]);
  }
}
