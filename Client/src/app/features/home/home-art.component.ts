import { Component, input } from '@angular/core';

export type HomeArt = 'FOLDER' | 'CALENDAR' | 'PROCESS' | 'REVIEW' | 'DONE' | 'EMPTY' | 'BANK' | 'PAYROLL' | 'ANSWER' | 'CLASSIFY' | 'MISA';

/** Hình minh họa và biểu tượng của Màn hình tổng quan. Chỉ để trang trí, chữ bên cạnh đã nói đủ. */
@Component({
  selector: 'app-home-art',
  standalone: true,
  template: `
    @switch (kind()) {
      @case ('FOLDER') {
        <svg viewBox="0 0 170 160" fill="none" aria-hidden="true">
          <path d="M8 66a9 9 0 0 1 9-9h30l12 11h84a9 9 0 0 1 9 9v66a9 9 0 0 1-9 9H36a9 9 0 0 1-9-7L8 66Z" fill="#006B68"/>
          <rect x="25" y="46" width="62" height="86" rx="8" transform="rotate(-8 25 46)" fill="#fff" stroke="#006B68" stroke-width="3"/>
          <path d="m38 65 24-3.500M40 78l34-5" stroke="#9FC4F3" stroke-width="5" stroke-linecap="round"/>
          <rect x="60" y="27" width="66" height="96" rx="8" transform="rotate(-5 60 27)" fill="#fff" stroke="#006B68" stroke-width="3"/>
          <path d="m75 45 30-2.600M77 59l38-3.300M78 72l24-2.100" stroke="#C5DBF7" stroke-width="5" stroke-linecap="round"/>
          <path d="M43 91a9 9 0 0 1 8.800-7H152a9 9 0 0 1 8.800 11l-11.600 50a9 9 0 0 1-8.800 7H32L43 91Z" fill="#24A673"/>
          <path d="M97 136v-32m-13 12 13-13 13 13" stroke="#fff" stroke-width="6" stroke-linecap="round" stroke-linejoin="round"/>
          <path d="m134 24 5-15m5 25 13-13m-9 24 15-3" stroke="#006B68" stroke-width="5" stroke-linecap="round"/>
        </svg>
      }
      @case ('CALENDAR') {
        <svg viewBox="0 0 200 170" fill="none" aria-hidden="true">
          <path d="M10 104c-8-37 24-63 62-66 44-4 104 4 116 46 11 40-24 70-84 74-49 3-86-17-94-54Z" fill="#EAF2FD"/>
          <path d="M42 42h112a9 9 0 0 1 9 9v85a9 9 0 0 1-9 9H38a9 9 0 0 1-9-10l4-85a9 9 0 0 1 9-8Z" fill="#fff" stroke="#6FA3E8" stroke-width="3"/>
          <path d="M42 42h112a9 9 0 0 1 9 9v18H32l1-19a9 9 0 0 1 9-8Z" fill="#6FA3E8"/>
          <path d="M60 52V36a8 8 0 0 1 16 0M90 52V36a8 8 0 0 1 16 0M120 52V36a8 8 0 0 1 16 0" stroke="#2F6FC4" stroke-width="5" stroke-linecap="round"/>
          <g fill="#C5DBF7"><rect x="48" y="82" width="17" height="13" rx="3"/><rect x="74" y="82" width="17" height="13" rx="3"/><rect x="100" y="82" width="17" height="13" rx="3"/><rect x="126" y="82" width="17" height="13" rx="3"/><rect x="48" y="102" width="17" height="13" rx="3"/><rect x="74" y="102" width="17" height="13" rx="3"/><rect x="100" y="102" width="17" height="13" rx="3"/><rect x="48" y="122" width="17" height="13" rx="3"/><rect x="74" y="122" width="17" height="13" rx="3"/></g>
          <circle cx="146" cy="127" r="27" fill="#fff" stroke="#2F6FC4" stroke-width="5"/>
          <path d="M146 112v16l11 6" stroke="#2F6FC4" stroke-width="5" stroke-linecap="round" stroke-linejoin="round"/>
          <path d="m163 26 5-15m6 23 13-12m-8 23 15-3" stroke="#3B82F6" stroke-width="5" stroke-linecap="round"/>
        </svg>
      }
      @case ('PROCESS') {
        <svg viewBox="0 0 200 170" fill="none" aria-hidden="true">
          <path d="M10 104c-8-37 24-63 62-66 44-4 104 4 116 46 11 40-24 70-84 74-49 3-86-17-94-54Z" fill="#E6F7F0"/>
          <path d="M58 22h54l30 30v84a9 9 0 0 1-9 9H58a9 9 0 0 1-9-9V31a9 9 0 0 1 9-9Z" fill="#fff" stroke="#006B68" stroke-width="3"/>
          <path d="M112 22v21a9 9 0 0 0 9 9h21" stroke="#006B68" stroke-width="3"/>
          <path d="M66 66h52M66 84h38M66 102h28" stroke="#A9DCCB" stroke-width="6" stroke-linecap="round"/>
          <circle cx="140" cy="122" r="28" fill="#24A673"/>
          <g class="turn"><path d="M127 119a14 14 0 0 1 25-5m1 11a14 14 0 0 1-25 5" stroke="#fff" stroke-width="5" stroke-linecap="round"/><path d="m154 104-1 11-11-1M126 140l1-11 11 1" stroke="#fff" stroke-width="5" stroke-linecap="round" stroke-linejoin="round"/></g>
        </svg>
      }
      @case ('REVIEW') {
        <svg viewBox="0 0 200 170" fill="none" aria-hidden="true">
          <path d="M10 104c-8-37 24-63 62-66 44-4 104 4 116 46 11 40-24 70-84 74-49 3-86-17-94-54Z" fill="#EAF2FD"/>
          <path d="M58 22h54l30 30v84a9 9 0 0 1-9 9H58a9 9 0 0 1-9-9V31a9 9 0 0 1 9-9Z" fill="#fff" stroke="#6FA3E8" stroke-width="3"/>
          <path d="M112 22v21a9 9 0 0 0 9 9h21" stroke="#6FA3E8" stroke-width="3"/>
          <path d="m64 68 5 5 9-10m-14 30 5 5 9-10m-14 30 5 5 9-10" stroke="#24A673" stroke-width="5" stroke-linecap="round" stroke-linejoin="round"/>
          <path d="M90 69h30M90 94h24M90 119h16" stroke="#C5DBF7" stroke-width="6" stroke-linecap="round"/>
          <circle cx="146" cy="124" r="27" fill="#fff" stroke="#2F6FC4" stroke-width="5"/>
          <path d="M146 109v16l11 6" stroke="#2F6FC4" stroke-width="5" stroke-linecap="round" stroke-linejoin="round"/>
        </svg>
      }
      @case ('DONE') {
        <svg viewBox="0 0 200 170" fill="none" aria-hidden="true">
          <path d="M10 104c-8-37 24-63 62-66 44-4 104 4 116 46 11 40-24 70-84 74-49 3-86-17-94-54Z" fill="#E6F7F0"/>
          <circle cx="100" cy="90" r="50" fill="#24A673"/><circle cx="100" cy="90" r="50" stroke="#fff" stroke-opacity=".5" stroke-width="4"/>
          <path d="m77 91 16 16 31-33" stroke="#fff" stroke-width="10" stroke-linecap="round" stroke-linejoin="round"/>
          <path d="m152 40 6-14m5 26 14-10M42 46l-9-12m2 28-15-5" stroke="#006B68" stroke-width="5" stroke-linecap="round"/>
        </svg>
      }
      @case ('EMPTY') {
        <svg viewBox="0 0 200 170" fill="none" aria-hidden="true">
          <path d="M10 104c-8-37 24-63 62-66 44-4 104 4 116 46 11 40-24 70-84 74-49 3-86-17-94-54Z" fill="#EEF3F8"/>
          <path d="M42 55a9 9 0 0 1 9-9h29l12 13h57a9 9 0 0 1 9 9v64a9 9 0 0 1-9 9H51a9 9 0 0 1-9-9V55Z" fill="#fff" stroke="#94A9BF" stroke-width="3"/>
          <path d="M42 78h116" stroke="#94A9BF" stroke-width="3"/><path d="M82 110h36" stroke="#C3D0DD" stroke-width="7" stroke-linecap="round"/>
        </svg>
      }
      @case ('BANK') { <svg viewBox="0 0 24 24" fill="currentColor" aria-hidden="true"><path d="M12 2.200 2.500 7.300v2h19v-2L12 2.200ZM4.500 11h2.600v6.500H4.500V11Zm6.200 0h2.600v6.500h-2.600V11Zm6.200 0h2.600v6.500h-2.600V11ZM2.500 19h19v2.500h-19V19Z"/></svg> }
      @case ('PAYROLL') { <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.200" stroke-linejoin="round" aria-hidden="true"><rect x="3" y="3.500" width="18" height="17" rx="2"/><path d="M3 9h18M3 14.800h18M10 3.500v17M15.600 9v11.500"/></svg> }
      @case ('ANSWER') { <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.200" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M5.500 4h13A2.500 2.500 0 0 1 21 6.500v8a2.500 2.500 0 0 1-2.500 2.500H11l-5 4v-4h-.500A2.500 2.500 0 0 1 3 14.500v-8A2.500 2.500 0 0 1 5.500 4Z"/><path d="M8 10.600h.010M12 10.600h.010M16 10.600h.010" stroke-width="2.800"/></svg> }
      @case ('CLASSIFY') { <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.200" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="m12 3 9 4.700-9 4.700-9-4.700L12 3Z"/><path d="m3.500 12.200 8.500 4.400 8.500-4.400M3.500 16.500 12 21l8.500-4.500"/></svg> }
      @case ('MISA') { <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M6 2.800h8.500L19.500 8v11.700a1.500 1.500 0 0 1-1.500 1.500H6a1.500 1.500 0 0 1-1.500-1.500V4.300A1.500 1.500 0 0 1 6 2.800Z"/><path d="M14 2.800V8.500h5.500M12 11.500v6m-2.500-2.400 2.500 2.500 2.500-2.500"/></svg> }
    }
  `,
  styles: `
    :host { display: block; flex: none; line-height: 0; }
    svg { width: 100%; height: 100%; }
    .turn { transform-origin: 140px 122px; animation: turn 3s linear infinite; }
    @keyframes turn { to { transform: rotate(360deg); } }
    @media (prefers-reduced-motion: reduce) { .turn { animation: none; } }
  `
})
export class HomeArtComponent { readonly kind = input.required<HomeArt>(); }
