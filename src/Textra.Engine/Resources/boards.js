// Offline viewer. Never inject markup from a diagram into the page.
(() => {
  const es = document.documentElement.lang.startsWith("es");
  const root = new URL(document.body.dataset.root || "./", location.href);
  function element(parent, tag, text) {
    const child = document.createElement(tag);
    if (text) child.textContent = text;
    parent.append(child);
    return child;
  }
  const viewers = new Map();
  for (const original of document.querySelectorAll("main img")) {
    if (!original.src.endsWith(".canvas.svg")) continue;
    const url = new URL(original.src);
    if (!url.href.startsWith(root.href)) continue;
    const path = decodeURIComponent(url.href.slice(root.href.length));
    const board = studioBoards[path];
    if (!board?.bounds) continue;
    const [x,y,w,h] = board.bounds.split(" ").map(Number);
    if (!(w>0 && h>0)) continue;
    const launch = document.createElement("button");
    launch.type = "button";
    launch.textContent = es ? "Explorar diagrama ↗" : "Explore diagram ↗";
    launch.style.cssText = "display:block;margin:8px auto;padding:6px 12px;cursor:pointer";
    original.after(launch);
    install(original, launch, board, [x,y,w,h], path);
  }
  function install(original, launch, board, [x,y,w,h], path) {
    launch.onclick = () => {
      const dialog = element(document.body,"dialog");
      dialog.style.cssText = "padding:0;border:1px solid #ced5e1;border-radius:14px;width:92vw;height:86vh;background:white;color:#25354a";
      dialog.setAttribute("aria-label", original.alt || launch.textContent);
      const bar = element(dialog,"div");
      bar.style.cssText = "height:52px;display:flex;align-items:center;justify-content:center;gap:8px;background:#f4f6fa";
      const viewport = element(dialog,"div");
      viewport.style.cssText = "overflow:hidden;position:relative;height:calc(100% - 52px);touch-action:none;cursor:grab";
      const stage = element(viewport,"div");
      stage.style.cssText = "position:absolute;transform-origin:0 0;width:"+w+"px;height:"+h+"px";
      const image = element(stage,"img");
      image.src = original.src;
      image.alt = original.alt;
      image.draggable = false;
      image.style.cssText = "display:block;width:100%;height:100%;max-width:none;pointer-events:none";
      const areas = [];
      for (const card of board.cards) {
        const [left,top,width,height] = card.box.split(" ").map(Number);
        const area = element(stage,card.page || card.url ? "a" : "span");
        area.style.cssText = "position:absolute;box-sizing:border-box;left:"+(left-x)+"px;top:"+(top-y)+"px;width:"+width+"px;height:"+height+"px";
        areas.push([area,card.layer]);
        area.title = card.label || "";
        if (card.nested && Object.hasOwn(studioBoards,card.nested)) {
          area.tabIndex=0;
          area.setAttribute("role","link");
          area.style.cursor="pointer";
          area.style.borderBottom="3px solid #3566e8";
          area.onpointerdown=e=>e.stopPropagation();
          area.onclick=()=>{
            dialog.close();
            if(!viewers.has(card.nested)) {
              const next=studioBoards[card.nested];
              const nestedImage=new Image();
              nestedImage.src=new URL("./"+card.nested,root).href;
              nestedImage.alt=card.label;
              install(nestedImage,document.createElement("button"),next,next.bounds.split(" ").map(Number),card.nested);
            }
            viewers.get(card.nested)();
          };
          area.onkeydown=e=>{if(e.key==="Enter")area.click();};
        }

        if (card.page || card.url) {
          area.href = card.url || new URL("./"+card.page,root).href;
          if (card.url) { area.target = "_blank"; area.rel = "noopener noreferrer"; }
          area.setAttribute("aria-label",card.label);
          area.draggable = false;
          area.style.borderBottom = "3px solid #3566e8";
        }
      }
      let scale, dx, dy, start;
      function draw() { stage.style.transform = "translate("+dx+"px,"+dy+"px) scale("+scale+")"; }
      function fit() {
        scale = Math.min(viewport.clientWidth/w, viewport.clientHeight/h);
        dx = (viewport.clientWidth-w*scale)/2;
        dy = (viewport.clientHeight-h*scale)/2;
        draw();
      }
      function zoom(k,a=viewport.clientWidth/2,b=viewport.clientHeight/2) {
        if (scale*k>24 || scale*k<0.00001) return;
        dx = a-(a-dx)*k;
        dy = b-(b-dy)*k;
        scale *= k;
        draw();
      }
      for(const [label,action] of [["−",()=>zoom(.8)], [es?"Ajustar":"Fit",fit], ["+",()=>zoom(1.25)], [es?"Cerrar":"Close",()=>dialog.close()]]) {
        const button=element(bar,"button",label);
        button.style.cssText="min-width:36px;padding:6px 10px;cursor:pointer";
        button.onclick=action;
      }
      const hidden=new Set();
      bar.style.overflowX="auto";
      for(const name of board.layers) {
        const toggle=element(bar,"button",name);
        toggle.setAttribute("aria-pressed","true");
        toggle.onclick=()=>{
          if(hidden.has(name))hidden.delete(name);else hidden.add(name);
          toggle.setAttribute("aria-pressed",String(!hidden.has(name)));
          toggle.style.opacity=hidden.has(name)?".5":"1";
          for(const [area,layer] of areas)area.hidden=hidden.has(layer);
          const parts=board.pieces.filter(p=>!hidden.has(p.layer)&&!hidden.has(p.end)).map(p=>p.xml);
          const svg='<svg xmlns="http://www.w3.org/2000/svg" viewBox="'+[x,y,w,h].join(" ")+'">'+parts.join("")+'</svg>';
          // Only ever use the reconstructed SVG as an image, never as live HTML.
          image.src="data:image/svg+xml;charset=utf-8,"+encodeURIComponent(svg);
        };
      }
      viewport.onwheel=e=>{
        e.preventDefault();
        const rect=viewport.getBoundingClientRect();
        zoom(e.deltaY<0?1.15:1/1.15,e.clientX-rect.left,e.clientY-rect.top);
      };
      viewport.onpointerdown=e=>{
        if(e.target.closest("a")) return;
        start=[e.clientX-dx,e.clientY-dy];
        viewport.setPointerCapture(e.pointerId);
      };
      viewport.onpointermove=e=>{if(start){dx=e.clientX-start[0];dy=e.clientY-start[1];draw();}};
      viewport.onlostpointercapture=()=>start=null;
      dialog.onclose=()=>dialog.remove();
      dialog.showModal();
      fit();
    };
    viewers.set(path,launch.onclick);
  }
})();
