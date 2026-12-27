import { workspaceInterceptor } from './core/auth/workspace';
import {
    ApplicationConfig,
    provideBrowserGlobalErrorListeners,
    provideZoneChangeDetection,
} from "@angular/core";
import { provideHttpClient, withFetch, withInterceptors } from "@angular/common/http";
import {provideRouter} from "@angular/router";

import {routes} from "./app.routes";
import { requestTrackerInterceptor } from "./core/work/request-tracker";
import { systemVersionInterceptor } from "./core/architecture/system-version.interceptor";

export const appConfig: ApplicationConfig = {
    providers: [
        provideBrowserGlobalErrorListeners(),
        provideZoneChangeDetection({eventCoalescing: true}),
        provideHttpClient(withFetch(), withInterceptors([workspaceInterceptor,systemVersionInterceptor,requestTrackerInterceptor])),
        provideRouter(routes),
    ],
};
