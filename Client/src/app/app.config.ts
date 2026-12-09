import {
    ApplicationConfig,
    provideBrowserGlobalErrorListeners,
    provideZoneChangeDetection,
} from "@angular/core";
import { provideHttpClient, withFetch, withInterceptors } from "@angular/common/http";
import {provideRouter} from "@angular/router";

import {routes} from "./app.routes";
import { systemVersionInterceptor } from "./core/architecture/system-version.interceptor";

export const appConfig: ApplicationConfig = {
    providers: [
        provideBrowserGlobalErrorListeners(),
        provideZoneChangeDetection({eventCoalescing: true}),
        provideHttpClient(withFetch(), withInterceptors([systemVersionInterceptor])),
        provideRouter(routes),
    ],
};
