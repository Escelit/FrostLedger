import { Routes } from '@angular/router';

export const INSURER_ROUTES: Routes = [
  {
    path: '',
    loadComponent: () =>
      import('./insurer-vault.component')
        .then(m => m.InsurerVaultComponent),
    title: 'FrostLedger — Parametric Insurance Vault',
  },
];
