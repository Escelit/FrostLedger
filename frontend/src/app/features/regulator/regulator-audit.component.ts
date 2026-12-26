import { Component, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { ApiService } from '../../core/services/api.service';

@Component({
  selector: 'fl-regulator-audit',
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
          <mat-icon mat-card-avatar>verified_user</mat-icon>
          <mat-card-title>Regulatory Audit Export</mat-card-title>
          <mat-card-subtitle>
            FDA DSCSA / 21 CFR Part 211 &amp; EU GDP Audit Trail
          </mat-card-subtitle>
        </mat-card-header>

        <mat-card-content>
          <form [formGroup]="form" (ngSubmit)="fetchJson()">
            <mat-form-field appearance="outline" class="full-width">
              <mat-label>Shipment ID</mat-label>
              <input matInput formControlName="shipmentId" placeholder="e.g. BATCH-2026-VAX-001" />
            </mat-form-field>

            <button mat-raised-button color="primary" type="submit" [disabled]="form.invalid || loading()">
              Export Audit Report (JSON)
            </button>
          </form>

          @if (reportJson()) {
            <pre class="json-preview">{{ reportJson() | json }}</pre>
          }
        </mat-card-content>
      </mat-card>
    </div>
  `,
  styles: [`
    .page-container { max-width: 760px; margin: 24px auto; padding: 0 16px; }
    .full-width { width: 100%; margin-top: 16px; }
    .json-preview { margin-top: 20px; padding: 12px; border-radius: 8px; background: #1e1e1e; color: #dcdcdc; overflow-x: auto; font-size: 12px; }
  `],
})
export class RegulatorAuditComponent {
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(ApiService);
  private readonly snack = inject(MatSnackBar);

  readonly loading = signal(false);
  readonly reportJson = signal<unknown | null>(null);

  readonly form = this.fb.nonNullable.group({
    shipmentId: ['', Validators.required],
  });

  fetchJson(): void {
    if (this.form.invalid) return;
    this.loading.set(true);
    this.api.getAuditReportJson(this.form.getRawValue().shipmentId).subscribe({
      next: report => {
        this.reportJson.set(report);
        this.loading.set(false);
      },
      error: () => {
        this.loading.set(false);
        this.snack.open('Failed to load audit report', 'Close', { duration: 3000 });
      },
    });
  }
}
