import { HttpInterceptorFn, HttpResponse } from '@angular/common/http';
import { inject } from '@angular/core';
import { tap } from 'rxjs';
import { ArchitectureSyncService } from './architecture-sync.service';

export const systemVersionInterceptor: HttpInterceptorFn = (req, next) => {
  const sync = inject(ArchitectureSyncService);

  return next(req).pipe(
    tap((event) => {
      if (event instanceof HttpResponse) {
        sync.observeResponseHeaders(
          event.headers.get('X-App-Version'),
          event.headers.get('X-Schema-Version'),
          event.headers.get('X-Rule-Version')
        );
      }
    })
  );
};
