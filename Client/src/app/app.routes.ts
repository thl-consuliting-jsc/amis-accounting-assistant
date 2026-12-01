import { Routes } from "@angular/router";
import { AccountingDashboardComponent } from './features/accounting/components/accounting-dashboard/accounting-dashboard.component';

export const routes: Routes = [
  { path: '', component: AccountingDashboardComponent },
  { path: 'fdi-einvoice', component: AccountingDashboardComponent },
  { path: '**', redirectTo: '' }
];
