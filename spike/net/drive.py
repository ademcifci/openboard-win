import ctypes,time,sys
d=ctypes.CDLL(r"dll-b/target/release/dll_b.dll")
for n in range(3):
    buf=ctypes.create_string_buffer(128)
    t=time.time(); r=d.sb_start(buf); t1=time.time()-t
    t=time.time(); time.sleep(1.5); s=d.sb_stop(); t2=time.time()-t-1.5
    print(f"cycle {n}: start rc={r} {t1*1000:.0f}ms id={buf.value.decode()[:12]}.. stop rc={s} {t2*1000:.0f}ms")
print("stop when not started rc=",d.sb_stop())
