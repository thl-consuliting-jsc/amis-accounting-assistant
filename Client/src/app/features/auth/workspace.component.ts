import {HttpClient} from '@angular/common/http';
import {apiBaseUrl} from '../../core/api-base-url';
import {firstValueFrom} from 'rxjs';
import {DrivePanelComponent} from './drive-panel.component';
import { Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Access } from '../../core/auth/workspace';
import { AuthService } from '../../core/auth/auth.service';
import { IamAdminService, DriveVaultSummaryDto } from '../../core/auth/iam-admin.service';
import { ETaxWorkspaceComponent } from '../etax/etax-workspace.component';

@Component({
  standalone:true, imports:[RouterLink,ETaxWorkspaceComponent,DrivePanelComponent],
  styles:[`
    :host{display:flex;flex-direction:column;height:100dvh;background:#f4f7fa;color:#153249;font:14px system-ui;overflow:auto}
    header{display:flex;align-items:center;gap:12px;flex-wrap:wrap;background:white;border-bottom:1px solid #d8e3eb;padding:12px 20px}
    strong{margin-right:auto;color:#075e61;font-size:16px}
    article{margin:6vh auto;background:white;padding:24px;border:1px solid #d8e3eb;border-radius:12px;max-width:90%}
    button,a,select{border:1px solid #c9dce3;border-radius:7px;background:white;padding:8px 12px;color:#006866;cursor:pointer;text-decoration:none}
    app-etax-workspace{flex:1;min-height:0;overflow:auto}
  `],
  template:`
  @let w = access.current();
  <header>
    <strong>{{w?.orgName || 'THL Consulting'}} · Trợ lý kế toán</strong>
    @if(access.list().length>1){<button (click)="change()">Đổi tổ chức</button>}
    @if(w){
      @if(codes().length){
        <select aria-label="Mã số thuế" [value]="mst()" (change)="chosen.set($any($event.target).value); drive.set(false)">
          @for(code of codes();track code){<option [value]="code">{{code}}</option>}
        </select>
      }
      @if(w.permissions.includes('IAM:MANAGE')){<a routerLink="/admin/iam">Quản trị tài khoản</a>}
      @if(hasDrive()){<button (click)="toggleDrive(w.orgId)">{{drive()?'Quay lại':'Kho Drive'}}</button>}
    }
    <span>{{access.email}}</span><button (click)="logout()">Đăng xuất</button>
  </header>
  @if(!w){
    <article>
    @if(access.unavailable){<h2>Chưa tải được quyền truy cập</h2><a href="/">Thử lại</a>}
    @else if(access.list().length){
      <h2>Chọn tổ chức</h2>
      @for(org of access.list();track org.orgId){<button (click)="access.select(org)">{{org.orgName}}</button>}
    } @else {<h2>Chưa có quyền truy cập</h2><p>Liên hệ quản trị viên để kiểm tra lời mời và phê duyệt Gmail này.</p><a href="/">Kiểm tra lại</a>}
    </article>
  } @else if(drive()){
    <article><h2>Kho Google Drive</h2>
      <p role="status">{{result}}</p>
      <app-drive-panel [workspace]="w"/>
      @for(d of drives();track d.vaultId){<p>{{d.ownerEmail}} · Còn {{d.freeBytes==null?'chưa xác minh':(d.freeBytes/1073741824).toFixed(2)+' GB'}} · Đã dùng {{(d.storageQuotaUsageBytes/1073741824).toFixed(2)}} GB <button (click)="refreshQuota(d.vaultId,w.orgId)">Kiểm tra dung lượng</button></p>}
      <p role="status">{{message()}}</p>
    </article>
  } @else if(mst()){
    @for(code of [mst()];track code){
      <app-etax-workspace [taxCode]="code" [rights]="w.companies[code]" />
    }
  } @else {<article><h2>{{w.orgName}}</h2><p>Chưa có mã số thuế được cấp quyền xem nghiệp vụ.</p>
    @if(w.role==='OWNER'){<a routerLink="/admin/iam">Thêm MST khách hàng</a>}</article>}
  `
})
export class WorkspaceComponent {
  readonly access = inject(Access);
  private auth = inject(AuthService);
  private iam = inject(IamAdminService);
  readonly chosen = signal('');
  readonly codes = computed(()=>Object.entries(this.access.current()?.companies ?? {})
    .filter(([,p])=>p.some(x=>['EINVOICE:VIEW','ETAX:VIEW','GNT:VIEW'].includes(x))).map(([key])=>key));
  readonly mst = computed(()=>this.codes().includes(this.chosen()) ? this.chosen() : this.codes()[0]);
  private outcome = new URLSearchParams(location.search).get('drive');
  readonly result=this.outcome==='linked'?'Đã liên kết kho.':this.outcome==='quota'?'Kho chưa đủ 10 GB trống hoặc chưa xác minh được dung lượng.':this.outcome?'Không thể liên kết kho. Kiểm tra tài khoản và quyền Google.':'';
  readonly hasDrive=computed(()=>this.access.current()?.permissions.includes('DRIVE:MANAGE') || Object.values(this.access.current()?.companies??{}).some(p=>p.some(x=>x.startsWith('DRIVE:'))));
  readonly drive = signal(false);
  ngOnInit(){const w=this.access.current();if(this.outcome && w && this.hasDrive())void this.toggleDrive(w.orgId);}
  readonly drives = signal<DriveVaultSummaryDto[]>([]);
  readonly message = signal('');
  change(){this.drive.set(false);this.drives.set([]);this.chosen.set('');this.access.select(null);}
  private http=inject(HttpClient);
  async refreshQuota(vault:string,org:string){
    this.message.set('Đang kiểm tra…');
    try {
      const res=await firstValueFrom(this.http.post<{message:string}>(apiBaseUrl()+'/identity/drive/vaults/'+vault+'/quota',{}));
      const rows=await this.iam.getDrives(org);
      if(this.access.current()?.orgId===org){this.drives.set(rows);this.message.set(res.message);}
    }catch{this.drives.set([]);this.message.set('Kiểm tra lại quyền và kết nối Gmail kho.');}
  }
  async toggleDrive(id:string){
    this.drive.update(x=>!x);
    if(!this.drive() || !this.access.current()?.permissions.includes('DRIVE:MANAGE')) return;
    this.drives.set([]);
    this.message.set('Đang tải…');
    try {
      const rows = await this.iam.getDrives(id);
      if(this.access.current()?.orgId===id) this.drives.set(rows);
      this.message.set(rows.length?'':'Chưa có kho Drive.');
    } catch {this.message.set('Không tải được kho Drive.');}
  }
  async logout(){await this.auth.logout();this.change();location.assign('/login');}
}
