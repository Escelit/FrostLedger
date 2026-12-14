import {
  Component, OnInit, inject, signal, computed
} from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { CommonModule } from '@angular/common';
import { MatCardModule } from '@angular/material/card';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatIconModule } from '@angular/material/icon';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatButtonModule } from '@angular/material/button';
import { MatChipsModule } from '@angular/material/chips';
import { MatExpansionModule } from '@angular/material/expansion';
import { ApiService, PassportResponse, BatchEntry } from '../../../core/services/api.service';

/**
 * Recipient-facing passport viewer.
 *
 * Loaded when a recipient scans the QR code attached to a shipment.
 * URL: /passport/:shipmentId
 *
 * Shows:
 *  - Overall condition status (green = intact, red = breached)
 *  - MKT (Mean Kinetic Temperature)
 *  - Full custody chain with handoff signatures
 *  - Per-leg Merkle batch list with anomaly flags
 *  - Downloadable audit report link
 */
@Component({
  selector: 'fl-passport-viewer',
  standalone: true,
  imports: [
    CommonModule,
    MatCardModule,
    MatProgressSpinnerModule,
    MatIconModule,
    MatTooltipModule,
    MatButtonModule,
    MatChipsModule,
    MatExpansionModule,
  ],
  template: `
    <div class="passport-container">

      <!-- Loading state -->
      @if (loading()) {
        <div class="loading-center">
          <mat-spinner diameter="48" />
          <p>Loading condition passport…</p>
        </div>
      }

      <!-- Error state -->
      @else if (error()) {
        <mat-card class="error-card">
          <mat-card-content>
            <mat-icon color="warn">error_outline</mat-icon>
            <p>{{ error() }}</p>
          </mat-card-content>
        </mat-card>
      }

      <!-- Passport loaded -->
      @else if (passport()) {
        <!-- Status banner -->
        <div class="status-banner" [class.intact]="passport()!.isIntact"
             [class.breached]="!passport()!.isIntact">
          <mat-icon>{{ passport()!.isIntact ? 'verified' : 'dangerous' }}</mat-icon>
          <span>{{ passport()!.isIntact ? 'COLD CHAIN INTACT' : 'BREACH DETECTED' }}</span>
        </div>

        <!-- Shipment summary card -->
        <mat-card class="summary-card">
          <mat-card-header>
            <mat-card-title>Shipment {{ passport()!.shipmentId | slice:0:12 }}…</mat-card-title>
            <mat-card-subtitle>Condition Passport</mat-card-subtitle>
          </mat-card-header>
          <mat-card-content>
            <div class="stat-row">
              <span class="label">Mean Kinetic Temperature</span>
              <span class="value" [class.warning]="mktWarning()">
                {{ passport()!.mktCelsius !== null
                  ? (passport()!.mktCelsius | number:'1.2-2') + ' °C'
                  : '—' }}
              </span>
            </div>
            <div class="stat-row">
              <span class="label">Total Batches</span>
              <span class="value">{{ passport()!.batches.length }}</span>
            </div>
            <div class="stat-row">
              <span class="label">Custody Legs</span>
              <span class="value">{{ passport()!.custodyLegs.length }}</span>
            </div>
          </mat-card-content>
        </mat-card>

        <!-- Custody chain -->
        <h3 class="section-title">Custody Chain</h3>
        <mat-accordion>
          @for (leg of passport()!.custodyLegs; track leg.handoffId) {
            <mat-expansion-panel>
              <mat-expansion-panel-header>
                <mat-panel-title>
                  <mat-icon class="leg-icon"
                    [class.ok]="leg.status === 'Accepted'"
                    [class.warn]="leg.status !== 'Accepted'">
                    {{ leg.status === 'Accepted' ? 'check_circle' : 'warning' }}
                  </mat-icon>
                  {{ leg.from | slice:0:8 }}… → {{ leg.to | slice:0:8 }}…
                </mat-panel-title>
                <mat-panel-description>
                  {{ leg.initiatedAt | date:'medium' }}
                </mat-panel-description>
              </mat-expansion-panel-header>

              <div class="leg-details">
                <div class="detail-row">
                  <span>Handoff ID</span>
                  <code>{{ leg.handoffId }}</code>
                </div>
                <div class="detail-row">
                  <span>Condition Root</span>
                  <code class="hash">{{ leg.conditionRoot }}</code>
                </div>
                <div class="detail-row">
                  <span>Accepted At</span>
                  <span>{{ leg.acceptedAt ? (leg.acceptedAt | date:'medium') : 'Pending' }}</span>
                </div>
                <div class="detail-row">
                  <span>Status</span>
                  <mat-chip [color]="leg.status === 'Accepted' ? 'primary' : 'warn'"
                            highlighted>
                    {{ leg.status }}
                  </mat-chip>
                </div>
              </div>
            </mat-expansion-panel>
          }
        </mat-accordion>

        <!-- Sensor batches -->
        <h3 class="section-title">Sensor Batches</h3>
        <div class="batch-grid">
          @for (batch of passport()!.batches; track batch.batchId) {
            <mat-card class="batch-card" [class.flagged]="batch.anomalyFlagged">
              <mat-card-content>
                <div class="batch-header">
                  <span class="batch-id">{{ batch.batchId | slice:0:10 }}…</span>
                  @if (batch.anomalyFlagged) {
                    <mat-icon color="warn"
                      matTooltip="Anomaly detected in this batch">warning</mat-icon>
                  }
                </div>
                <div class="batch-stats">
                  <span>{{ tempRange(batch) }}</span>
                  <span>{{ batch.readingCount }} readings</span>
                </div>
                <div class="batch-period">
                  {{ batch.periodStart | date:'shortTime' }} –
                  {{ batch.periodEnd | date:'shortTime' }}
                </div>
                <div class="merkle-root" [matTooltip]="batch.merkleRoot">
                  Root: {{ batch.merkleRoot | slice:0:16 }}…
                </div>
              </mat-card-content>
            </mat-card>
          }
        </div>

        <!-- Download report -->
        <div class="actions">
          <a mat-raised-button color="primary" [href]="reportUrl()" target="_blank">
            <mat-icon>download</mat-icon>
            Download Audit Report (PDF)
          </a>
        </div>
      }

    </div>
  `,
  styleUrl: './passport-viewer.component.scss',
})
export class PassportViewerComponent implements OnInit {
  private readonly route = inject(ActivatedRoute);
  private readonly api = inject(ApiService);

  readonly passport = signal<PassportResponse | null>(null);
  readonly loading = signal(true);
  readonly error = signal<string | null>(null);

  readonly mktWarning = computed(() => {
    const p = this.passport();
    return p?.mktCelsius != null && p.mktCelsius > 8;
  });

  readonly reportUrl = computed(() => {
    const id = this.passport()?.shipmentId;
    return id ? `/api/v1/shipments/${id}/audit-report?format=pdf` : '#';
  });

  ngOnInit(): void {
    const shipmentId = this.route.snapshot.paramMap.get('shipmentId')!;
    this.api.getPassport(shipmentId).subscribe({
      next: (p) => { this.passport.set(p); this.loading.set(false); },
      error: (e) => {
        this.error.set(e.message ?? 'Failed to load passport');
        this.loading.set(false);
      },
    });
  }

  tempRange(batch: BatchEntry): string {
    const min = (batch.minTempDeciDegrees / 10).toFixed(1);
    const max = (batch.maxTempDeciDegrees / 10).toFixed(1);
    return `${min}°C – ${max}°C`;
  }
}
