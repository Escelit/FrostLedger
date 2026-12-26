import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';

// ── DTOs (mirror backend DTOs) ────────────────────────────────────────────────

export interface ShipmentDetail {
  shipmentId: string;
  status: string;
  currentCustodian: string;
  breachCount: number;
  createdAt: string;
}

export interface PassportResponse {
  shipmentId: string;
  custodyLegs: CustodyLeg[];
  batches: BatchEntry[];
  mktCelsius: number | null;
  isIntact: boolean;
}

export interface CustodyLeg {
  handoffId: string;
  from: string;
  to: string;
  conditionRoot: string;
  initiatedAt: string;
  acceptedAt: string | null;
  status: string;
}

export interface BatchEntry {
  batchId: string;
  legId: string;
  merkleRoot: string;
  readingCount: number;
  minTempDeciDegrees: number;
  maxTempDeciDegrees: number;
  periodStart: string;
  periodEnd: string;
  anomalyFlagged: boolean;
}

export interface BreachRecord {
  breachId: string;
  breachType: string;
  occurredAt: string;
  durationSeconds: number;
  maxDeviationCelsius: number;
  status: string;
  evidenceHash: string;
}

export interface VerifyReadingRequest {
  batchId: string;
  timestampUnixMs: number;
  tempDeciDegrees: number;
  humidityDeciPercent: number;
  deviceId: string;
  proofHashes: string[];
  proofDirections: boolean[];
}

export interface VerifyReadingResponse {
  isValid: boolean;
  committedRoot: string;
  message?: string;
}

export interface CreateShipmentRequest {
  shipmentId: string;
  productHash: string;
  manufacturerAddress: string;
  tempMinCelsius: number;
  tempMaxCelsius: number;
  humidityMaxPercent: number;
}

// ── Service ───────────────────────────────────────────────────────────────────

@Injectable({ providedIn: 'root' })
export class ApiService {
  private readonly http = inject(HttpClient);
  private readonly base = environment.apiUrl;

  // ── Shipments ─────────────────────────────────────────────────────────────

  createShipment(req: CreateShipmentRequest): Observable<{ shipmentId: string; transactionHash: string }> {
    return this.http.post<{ shipmentId: string; transactionHash: string }>(
      `${this.base}/api/v1/shipments`, req
    );
  }

  getShipment(shipmentId: string): Observable<ShipmentDetail> {
    return this.http.get<ShipmentDetail>(`${this.base}/api/v1/shipments/${shipmentId}`);
  }

  getPassport(shipmentId: string): Observable<PassportResponse> {
    return this.http.get<PassportResponse>(
      `${this.base}/api/v1/shipments/${shipmentId}/passport`
    );
  }

  getBreaches(shipmentId: string): Observable<BreachRecord[]> {
    return this.http.get<BreachRecord[]>(
      `${this.base}/api/v1/shipments/${shipmentId}/breaches`
    );
  }

  verifyReading(shipmentId: string, req: VerifyReadingRequest): Observable<VerifyReadingResponse> {
    return this.http.post<VerifyReadingResponse>(
      `${this.base}/api/v1/shipments/${shipmentId}/verify-reading`, req
    );
  }

  getAuditReportJson(shipmentId: string): Observable<unknown> {
    return this.http.get(
      `${this.base}/api/v1/shipments/${shipmentId}/audit-report`,
      { params: new HttpParams().set('format', 'json') }
    );
  }

  getAuditReportPdf(shipmentId: string): Observable<Blob> {
    return this.http.get(
      `${this.base}/api/v1/shipments/${shipmentId}/audit-report`,
      { params: new HttpParams().set('format', 'pdf'), responseType: 'blob' }
    );
  }
}
