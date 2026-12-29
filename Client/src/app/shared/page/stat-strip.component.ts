import { NgTemplateOutlet } from '@angular/common';
import { Component, input } from '@angular/core';

export type StatTone = 'teal' | 'green' | 'amber' | 'blue' | 'red';

/** Một ô số liệu ở đầu trang. */
export interface PageStat {
  label: string;
  value: string | number;
  icon: string;
  tone: StatTone;
  /** Dòng nhỏ dưới số. */
  note?: string;
  /** Con số cần chú ý: tô chữ theo tone. */
  loud?: boolean;
  /** Bấm vào ô, ví dụ để lọc bảng bên dưới. */
  run?: () => void;
}

@Component({
  standalone: true,
  selector: 'app-stat-strip',
  imports: [NgTemplateOutlet],
  styles: [`
    :host { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(100%, 170px), 1fr)); gap: 14px; padding: 4px var(--page-x, 20px) 2px; }
    .stat { display: flex; align-items: center; gap: 14px; min-width: 0; box-sizing: border-box; margin: 0; padding: 13px 15px; background: #fff; border: 1px solid var(--ui-border); border-radius: 12px; box-shadow: 0 1px 3px rgba(15, 23, 42, .04); font: inherit; text-align: left; color: var(--ui-ink); }
    button.stat { cursor: pointer; }
    button.stat:hover { border-color: var(--ui-primary); }
    .icon { width: 46px; height: 46px; flex: 0 0 46px; border-radius: 12px; display: inline-grid; place-items: center; font-size: 18px; }
    .teal { background: var(--ui-soft); color: var(--ui-primary); }
    .green { background: var(--ui-ok-chip); color: #16a34a; }
    .amber { background: var(--ui-warn-chip); color: #d97706; }
    .blue { background: var(--ui-info-soft); color: var(--ui-info); }
    .red { background: var(--ui-danger-chip); color: var(--ui-danger); }
    .text { display: flex; flex-direction: column; gap: 2px; min-width: 0; }
    small { color: var(--ui-sub); font-size: 12px; font-weight: 600; overflow-wrap: anywhere; }
    strong { font-size: clamp(17px, 1.35vw, 22px); font-weight: 800; letter-spacing: -.01em; overflow-wrap: anywhere; font-variant-numeric: tabular-nums; }
    strong.amber { background: none; color: var(--ui-warn); }
    strong.red { background: none; color: var(--ui-danger); }
    strong.green { background: none; color: var(--ui-ok); }
    @media (max-width: 720px) {
      :host { grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 8px; padding-left: var(--page-x, 12px); padding-right: var(--page-x, 12px); }
      .stat { padding: 10px; }
      .icon { display: none; }
      strong { font-size: 16px; }
    }
  `],
  template: `
    <ng-template #body let-s>
      <span [class]="'icon ' + s.tone"><i [class]="s.icon" aria-hidden="true"></i></span>
      <span class="text">
        <small>{{ s.label }}</small>
        <strong [class]="s.loud ? s.tone : ''">{{ s.value }}</strong>
        @if (s.note) { <small>{{ s.note }}</small> }
      </span>
    </ng-template>
    @for (s of stats(); track $index) {
      @if (s.run) {
        <button type="button" class="stat" (click)="s.run()"><ng-container [ngTemplateOutlet]="body" [ngTemplateOutletContext]="{ $implicit: s }" /></button>
      } @else {
        <div class="stat"><ng-container [ngTemplateOutlet]="body" [ngTemplateOutletContext]="{ $implicit: s }" /></div>
      }
    }
  `
})
export class StatStripComponent {
  readonly stats = input.required<readonly PageStat[]>();
}
