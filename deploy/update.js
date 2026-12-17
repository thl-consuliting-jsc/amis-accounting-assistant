(() => {
  const revision = document.currentScript.dataset.revision;
  const timer = setInterval(async () => {
    if (document.hidden) return;
    try {
      const response = await fetch('/thl-release.txt', {cache:'no-store'});
      const latest = (await response.text()).trim();
      if (!response.ok || !/^[a-f0-9]{40}$/.test(latest) || latest === revision) return;
      clearInterval(timer);
      const bar = document.createElement('aside');
      bar.setAttribute('role','status');
      bar.style.cssText='position:fixed;bottom:20px;right:16px;max-width:calc(100% - 72px);padding:16px;background:#123449;color:white;box-shadow:0 6px 20px #0003;border-radius:10px;font:14px system-ui;z-index:2147483647';
      bar.append('Có bản mới. Hãy lưu công việc trước khi tải lại. ');
      for (const label of ['Để sau','Tải lại']) {
        const btn=document.createElement('button');
        btn.textContent=label;
        btn.style.cssText='padding:8px 12px;margin:5px;border:0;border-radius:6px;cursor:pointer';
        btn.onclick=()=>label==='Để sau'?bar.remove():location.reload();
        bar.append(btn);
      }
      document.body.append(bar);
    } catch { /* Retry on the next poll. */ }
  }, 60000);
})();
