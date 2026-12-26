import { Routes } from '@angular/router';

export const REGULATOR_ROUTES: Routes = [
  {
    path: '',
    loadComponent: () =>
      import('./regulator-audit.component')
        .then(m => m.RegulatorAuditComponent),
    title: 'FrostLedger — Regulatory Audit',
  },
];
