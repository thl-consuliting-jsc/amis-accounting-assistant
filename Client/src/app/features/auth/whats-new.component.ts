import { ChangeDetectionStrategy, Component, ElementRef, afterNextRender, output, viewChild } from '@angular/core';
import changelog from '../../../../../CHANGELOG.md';

/** Đọc CHANGELOG.md ở gốc repo: mỗi bản là một dòng "## v1.2.3 (ngày)" và các gạch đầu dòng. */
export const releases = changelog.split(/^## /m).slice(1).map(block => {
  const [head, ...lines] = block.split(/\r?\n/);
  const [, version, date] = /^(\S+) \((.+)\)/.exec(head) ?? [];
  return { version, date, changes: lines.filter(l => l.startsWith('- ')).map(l => l.slice(2)) };
});

@Component({
  selector: 'app-whats-new',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <dialog #box aria-labelledby="whats-new-title" (close)="closed.emit()" (click)="outside($event)">
      <header>
        <h2 id="whats-new-title">Có gì mới</h2>
        <button type="button" aria-label="Đóng" (click)="box.close()"><i class="fa-solid fa-xmark" aria-hidden="true"></i></button>
      </header>
      <div class="list" tabindex="0" role="region" aria-labelledby="whats-new-title">
        @for (r of releases; track r.version) {
          <section>
            <h3>{{ r.version }} <span>{{ r.date }}</span></h3>
            <ul>@for (c of r.changes; track c) { <li>{{ c }}</li> }</ul>
          </section>
        }
      </div>
    </dialog>`,
  styles: `
    dialog { width: min(520px, calc(100vw - 24px)); max-height: min(640px, calc(100dvh - 48px)); padding: 0; border: 1px solid var(--ui-border); border-radius: 12px; background: #fff; color: var(--ui-ink); overflow: hidden; }
    dialog[open] { display: flex; flex-direction: column; }
    dialog::backdrop { background: rgb(15 23 42 / 46%); }
    header { display: flex; align-items: center; justify-content: space-between; padding: 12px 12px 12px 20px; border-bottom: 1px solid var(--ui-border); }
    h2 { margin: 0; font-size: 17px; }
    button { width: 36px; height: 36px; border: 1px solid var(--ui-border); border-radius: 8px; background: transparent; color: inherit; cursor: pointer; }
    .list { overflow-y: auto; padding: 4px 20px 16px; }
    section + section { border-top: 1px solid var(--ui-border); }
    h3 { margin: 14px 0 6px; font-size: 15px; }
    h3 span { margin-left: 6px; color: var(--ui-muted); font-size: 13px; font-weight: 400; }
    ul { margin: 0 0 14px; padding-left: 18px; font-size: 14px; line-height: 1.6; }
    button:focus-visible, .list:focus-visible { outline: 2px solid var(--ui-primary); outline-offset: -2px; }`
})
export class WhatsNewComponent {
  readonly closed = output<void>();
  readonly releases = releases;
  private readonly box = viewChild.required<ElementRef<HTMLDialogElement>>('box');

  constructor() { afterNextRender(() => this.box().nativeElement.showModal()); }

  outside(event: Event) {
    if (event.target === this.box().nativeElement) this.box().nativeElement.close();
  }
}
