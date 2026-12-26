import { Routes } from '@angular/router';

export const MANUFACTURER_ROUTES: Routes = [
  {
    path: '',
    loadComponent: () =>
      import('./create-shipment/create-shipment.component')
        .then(m => m.CreateShipmentComponent),
    title: 'FrostLedger — Register Shipment',
  },
];
