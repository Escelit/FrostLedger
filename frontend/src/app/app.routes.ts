import { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    redirectTo: 'manufacturer',
    pathMatch: 'full',
  },
  {
    path: 'manufacturer',
    loadChildren: () =>
      import('./features/manufacturer/manufacturer.routes').then(m => m.MANUFACTURER_ROUTES),
  },
  {
    path: 'logistics',
    loadChildren: () =>
      import('./features/logistics/logistics.routes').then(m => m.LOGISTICS_ROUTES),
  },
  {
    path: 'passport/:shipmentId',
    loadComponent: () =>
      import('./features/recipient/passport-viewer/passport-viewer.component')
        .then(m => m.PassportViewerComponent),
    title: 'FrostLedger — Condition Passport',
  },
  {
    path: 'regulator',
    loadChildren: () =>
      import('./features/regulator/regulator.routes').then(m => m.REGULATOR_ROUTES),
  },
  {
    path: 'insurer',
    loadChildren: () =>
      import('./features/insurer/insurer.routes').then(m => m.INSURER_ROUTES),
  },
  {
    path: '**',
    redirectTo: 'manufacturer',
  },
];
