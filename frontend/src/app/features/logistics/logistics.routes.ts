import { Routes } from '@angular/router';

export const LOGISTICS_ROUTES: Routes = [
  {
    path: '',
    loadComponent: () =>
      import('./logistics-handoff.component')
        .then(m => m.LogisticsHandoffComponent),
    title: 'FrostLedger — Custody Handoff',
  },
];
