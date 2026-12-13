import openvino as ov, time, sys, numpy as np
d=sys.argv[1]; dev=sys.argv[2]; T=int(sys.argv[3])
core=ov.Core()
core.set_property({"CACHE_DIR": "C:/Users/mishr/AppData/Local/Temp/claude/s/850215834015/scratchpad/ovcache"})
t=time.time(); m=core.read_model(f"{d}/encoder.int8.onnx"); print("read",round(time.time()-t,1),"s")
m.reshape({"audio_signal":[1,128,T],"length":[1]})
t=time.time()
try:
    c=core.compile_model(m,dev); print("compile",dev,round(time.time()-t,1),"s")
except Exception as e:
    print("COMPILE FAIL",dev,str(e)[:1500]); sys.exit(1)
r=c.create_infer_request()
x=np.random.randn(1,128,T).astype(np.float32); L=np.array([T],dtype=np.int64)
for i in range(3):
    t=time.time(); out=r.infer({"audio_signal":x,"length":L}); print("infer",round((time.time()-t)*1000),"ms")
print([o.shape for o in out.values()])
