// Run with node tests/frame-pacing.cjs. Drive the display clock independently of delivery.
const assert=require("node:assert/strict");
const fs=require("node:fs");
const path=require("node:path");
const vm=require("node:vm");
const source=fs.readFileSync(path.join(__dirname,"../src/video.js"),"utf8");

function simulate(fps,refreshHz,burstMs,displayPause=false) {
  const events=[], handles=new Map(), frames=[], draws=[];
  let now=0, sequence=0;
  const Display=vm.runInNewContext(source+"\nFramePacer",{
    performance:{now:()=>now},
    requestAnimationFrame:fn=>{handles.set(++sequence,fn);return sequence;},
    cancelAnimationFrame:id=>handles.delete(id)
  });
  const display=new Display(fps,frame=>draws.push({time:now,pts:frame.timestamp/1000,arrived:frame.arrived}));
  for(let i=0;i<4*fps;i++){
    const pts=i*1000/fps;
    const arrived=burstMs?Math.ceil(pts/burstMs)*burstMs:pts;
    events.push({time:arrived,run:()=>{
      const frame={timestamp:pts*1000,arrived,closed:false,close(){assert(!this.closed);this.closed=true;}};
      frames.push(frame); display.push(frame);
    }});
  }
  for(let i=0;i<4*refreshHz;i++) {
    const time=i*1000/refreshHz;
    if(displayPause && time>=1200 && time<1700)continue;
    events.push({time,run:()=>{
      const callbacks=[...handles.values()]; handles.clear();callbacks.forEach(fn=>fn(now));
    }});
  }
  for(const event of events.sort((a,b)=>a.time-b.time)){now=event.time;event.run();}
  display.close();
  assert.equal(handles.size,0);
  assert(frames.every(frame=>frame.closed),"all decoded frames released");
  for(let i=1;i<draws.length;i++){
    assert(draws[i].pts>draws[i-1].pts,"frames displayed in source order");
    assert(draws[i].time-draws[i-1].time>=1000/refreshHz-.01,"at most one draw per refresh");
  }
  return draws;
}

for(const refresh of [60,90,120,165]){
  const draws=simulate(60,refresh,50);
  assert(draws.length>=228,"keep at least 95% of source frames at "+refresh+" Hz");
  const gaps=draws.slice(1).map((d,i)=>d.time-draws[i].time).sort((a,b)=>a-b);
  assert(gaps[Math.floor(gaps.length*.95)]<26,"50 ms bursts are spread over refreshes");
}
const slowScreen=simulate(120,60,50);
assert(slowScreen.length>=224 && slowScreen.length<=240);
assert(Math.max(...slowScreen.map(d=>d.time-d.arrived))<=81,"slow screens stay near live");
const resumed=simulate(60,60,50,true).find(d=>d.time>=1700);
assert(resumed && resumed.time-resumed.pts<=130,"recover near live after a display stall");
assert(simulate(5,60,0).length>=19,"low-FPS presets still deliver sparse frames");
console.log("Frame pacing passed at 60/90/120/165 Hz, including burst delivery, slow screens, pause and cleanup.");
