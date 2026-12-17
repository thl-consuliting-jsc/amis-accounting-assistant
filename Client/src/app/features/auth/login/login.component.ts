import { CommonModule } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  HostListener,
  OnInit,
  computed,
  inject,
  signal
} from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { AuthService } from '../../../core/auth/auth.service';

type InfoModalTopic = 'help' | 'terms' | 'privacy' | null;

@Component({
  selector: 'app-login',
  standalone: true,
  imports: [CommonModule],
  templateUrl: './login.component.html',
  styleUrl: './login.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush
})
export class LoginComponent implements OnInit {
  private readonly auth = inject(AuthService);
  private readonly route = inject(ActivatedRoute);

  readonly authState = this.auth.state;
  readonly errorMessage = this.auth.errorMessage;
  readonly pendingEmail = this.auth.pendingEmail;
  readonly isAuthenticating = computed(() => this.authState() === 'authenticating');
  readonly activeInfoTopic = signal<InfoModalTopic>(null);

  private returnUrl = '/';

  ngOnInit(): void {
    const query = this.route.snapshot.queryParamMap;
    const requestedReturn = query.get('returnUrl');
    if (requestedReturn && requestedReturn.startsWith('/') && !requestedReturn.startsWith('//')) {
      this.returnUrl = requestedReturn;
    }

    this.auth.applyCallbackQueryParams({
      authStatus: query.get('auth_status'),
      error: query.get('error_description') ?? query.get('error'),
      email: query.get('email')
    });
  }

  onContinueWithGoogle(): void {
    void this.auth.signInWithGoogle(this.returnUrl);
  }

  openInfo(topic: Exclude<InfoModalTopic, null>): void {
    this.activeInfoTopic.set(topic);
  }

  closeInfo(): void {
    this.activeInfoTopic.set(null);
  }

  @HostListener('document:keydown.escape')
  onEscapeKey(): void {
    if (this.activeInfoTopic() !== null) {
      this.closeInfo();
    }
  }
}
