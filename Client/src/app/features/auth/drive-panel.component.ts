import {Component,inject,input,signal,computed} from '@angular/core';
import {HttpClient} from '@angular/common/http';
import {firstValueFrom} from 'rxjs';
import {apiBaseUrl} from '../../core/api-base-url';
import {Workspace} from '../../core/auth/workspace';

@Component({
  standalone:true,selector:'app-drive-panel',
  styles:[`
    :host{display:block;min-width:min(560px,75vw)}
    section{border-top:1px solid #ddd;padding:12px 0}
    button,select{padding:9px 12px;margin:4px;border-radius:7px;background:white;border:1px solid #bfd2db;color:#075e61;cursor:pointer}
    button:disabled{opacity:.5}
    p{overflow-wrap:anywhere}
  `],
  template:`
    @if(codes().length){
      <section>
        <label>Chứng từ theo MST
          <select [value]="mst()" (change)="pick($any($event.target).value)" [disabled]="busy()">
            @for(code of codes();track code){<option [value]="code">{{code}}</option>}
          </select>
        </label>
        @if(['OWNER','DRIVE_MANAGER'].includes(workspace().role) && can('MANAGE')){
          <p>Chọn Gmail lưu trữ của công ty. Kho cần còn trống ít nhất 10 GB. Khi đổi kho, tệp mới sẽ vào kho mới.</p>
          <button [disabled]="busy()" (click)="link()">Liên kết hoặc đổi Gmail kho</button>
          @if(workspace().role==='OWNER'){
            <button [disabled]="busy()" (click)="unlink()">Ngắt kho cho MST này</button>
          } @else {<p>Liên kết bằng chính tài khoản Google quản lý Drive đang đăng nhập.</p>}
          <p>Ứng dụng tạo Bước 1–9 và Nhóm A theo MST. Bảng kê và chi tiết sản phẩm được cập nhật theo tháng trong Bước 1.</p>
        }
        @if(can('READ')){<button [disabled]="busy()" (click)="load()">Xem chứng từ</button>}
        @if(can('WRITE')){
          <p><label>Tải chứng từ lên (tối đa 25 MB) <input type="file" [disabled]="busy()" (change)="upload($any($event.target))"/></label></p>
        }
        <p role="status">{{busy()?'Đang xử lý…':message()}}</p>
        @for(doc of files();track doc.id){
          <p><button [disabled]="busy()" (click)="download(doc)">Tải xuống</button> {{doc.name}} · {{doc.bytes}} byte</p>
        }
      </section>
    }
  `
})
export class DrivePanelComponent {
  readonly workspace=input.required<Workspace>();
  readonly codes=computed(()=>Object.keys(this.workspace().companies).filter(k=>this.workspace().companies[k].some(p=>p.startsWith('DRIVE:'))));
  readonly chosen=signal('');
  readonly mst=computed(()=>this.chosen()||this.codes()[0]);
  readonly files=signal<{id:string,name:string,bytes:number}[]>([]);
  readonly message=signal('');
  readonly busy=signal(false);
  readonly http=inject(HttpClient);
  can(op:string){return this.workspace().companies[this.mst()]?.includes('DRIVE:'+op);}
  pick(code:string){this.chosen.set(code);this.files.set([]);this.message.set('');}
  url(){return apiBaseUrl()+'/identity/drive/'+encodeURIComponent(this.mst());}
  async run(action:()=>Promise<void>){
    if(this.busy())return;
    this.busy.set(true);
    try {await action();}
    catch(e:any){
      this.files.set([]);
      this.message.set(e?.error?.message || (e.status===404?'Chưa liên kết kho cho MST này.':'Kiểm tra quyền truy cập và kết nối Drive.'));
    } finally{this.busy.set(false);}
  }
  link(){return this.run(async()=>{
    const result=await firstValueFrom(this.http.get<{authorizationUrl:string}>(apiBaseUrl()+'/identity/auth/google/start',{params:{mode:'link_vault',taxCode:this.mst()}}));
    location.assign(result.authorizationUrl);
  });}
  unlink(){
    if(confirm('Ngừng truy cập từ ứng dụng với MST '+this.mst()+'? Các tệp gốc vẫn nằm trên Drive.'))
      return this.run(async()=>{await firstValueFrom(this.http.post(this.url()+'/unlink',{}));this.files.set([]);this.message.set('Đã ngắt kho cho MST này.');});
    return;
  }
  load(){return this.run(async()=>{
    const docs=await firstValueFrom(this.http.get<{id:string,name:string,bytes:number}[]>(this.url()+'/files'));
    this.files.set(docs);
    this.message.set(docs.length+' chứng từ');
  });}
  upload(input:HTMLInputElement){
    const file=input.files?.[0]; if(!file)return;
    input.value='';
    const form=new FormData();form.append('file',file);
    return this.run(async()=>{
      const result=await firstValueFrom(this.http.post<{duplicate:boolean}>(this.url()+'/files',form));
      this.message.set(result.duplicate?'Tệp này đã có trong kho.':'Đã tải lên. Chọn Xem chứng từ để cập nhật danh sách.');
    });
  }
  download(doc:{id:string,name:string}){return this.run(async()=>{
    const blob=await firstValueFrom(this.http.get(this.url()+'/files/'+doc.id,{responseType:'blob'}));
    const a=document.createElement('a');a.href=URL.createObjectURL(blob);a.download=doc.name;a.click();
    setTimeout(()=>URL.revokeObjectURL(a.href),1000);
  });}
}
