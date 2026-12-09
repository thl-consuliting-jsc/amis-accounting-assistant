import { Routes } from "@angular/router";
import { AccountingDashboardComponent } from './features/accounting/components/accounting-dashboard/accounting-dashboard.component';

export const routes: Routes = [
  { path: '', component: AccountingDashboardComponent },
  { path: 'etax', component: AccountingDashboardComponent },
  { path: 'fdi-einvoice', redirectTo: 'etax', pathMatch: 'full' },
  { path: '**', redirectTo: '' }
];
