using System.Runtime.InteropServices;

// winmm owns precisely one buffer so recording is physically bounded even if the UI stalls.
// No callbacks, filesystem, temporary WAVs, or third-party native binaries.
internal sealed class WindowsMicCapture : IDisposable {
    const int Rate=16000,Capacity=Rate*2*60;
    const uint Mapper=0xffffffff;
    [StructLayout(LayoutKind.Sequential, Pack=2)] struct Format {public ushort tag,channels; public uint samples,bytesPerSec; public ushort align,bits,extra;}
    [StructLayout(LayoutKind.Sequential)] struct Header {public IntPtr data;public uint length,recorded;public UIntPtr user;public uint flags,loops;public IntPtr next;public UIntPtr reserved;}
    [DllImport("winmm.dll",ExactSpelling=true)] static extern uint waveInOpen(out IntPtr h,uint device,ref Format format,IntPtr callback,IntPtr instance,uint flags);
    [DllImport("winmm.dll",ExactSpelling=true)] static extern uint waveInPrepareHeader(IntPtr h,IntPtr header,uint size);
    [DllImport("winmm.dll",ExactSpelling=true)] static extern uint waveInUnprepareHeader(IntPtr h,IntPtr header,uint size);
    [DllImport("winmm.dll",ExactSpelling=true)] static extern uint waveInAddBuffer(IntPtr h,IntPtr header,uint size);
    [DllImport("winmm.dll",ExactSpelling=true)] static extern uint waveInStart(IntPtr h);
    [DllImport("winmm.dll",ExactSpelling=true)] static extern uint waveInReset(IntPtr h);
    [DllImport("winmm.dll",ExactSpelling=true)] static extern uint waveInClose(IntPtr h);
    readonly uint size=(uint)Marshal.SizeOf<Header>();IntPtr h,data,hdr;bool prepared;
    static void Check(uint result){if(result!=0)throw new InvalidOperationException("Не удалось использовать микрофон. Проверьте устройство по умолчанию и разрешение Windows.");}
    internal WindowsMicCapture(){
        try{
            var fmt=new Format {tag=1,channels=1,samples=Rate,bytesPerSec=Rate*2,align=2,bits=16};
            Check(waveInOpen(out h,Mapper,ref fmt,IntPtr.Zero,IntPtr.Zero,0));
            hdr=Marshal.AllocHGlobal((int)size);data=Marshal.AllocHGlobal(Capacity);
            Marshal.StructureToPtr(new Header{data=data,length=Capacity},hdr,false);
            Check(waveInPrepareHeader(h,hdr,size));prepared=true;
            Check(waveInAddBuffer(h,hdr,size));Check(waveInStart(h));
        }catch{Dispose();throw;}
    }
    internal byte[] Finish(){
        try{
            if(h==IntPtr.Zero)throw new ObjectDisposedException(nameof(WindowsMicCapture));
            // Reset stops acquisition AND returns all queued headers to the application.
            Check(waveInReset(h));var header=Marshal.PtrToStructure<Header>(hdr);
            if(header.recorded==0||header.recorded>Capacity||header.recorded%2!=0||(header.flags&1)==0)throw new InvalidOperationException("Запись пустая. Проверьте вход микрофона.");
            byte[] pcm=new byte[(int)header.recorded];Marshal.Copy(data,pcm,0,pcm.Length);return pcm;
        }finally{Dispose();}
    }
    public void Dispose(){
        if(h!=IntPtr.Zero){
            waveInReset(h);
            if(prepared&&waveInUnprepareHeader(h,hdr,size)!=0)return; // A faulty driver still owns the memory.
            prepared=false;waveInClose(h);h=IntPtr.Zero;
        }
        if(hdr!=IntPtr.Zero){Marshal.FreeHGlobal(hdr);hdr=IntPtr.Zero;}
        if(data!=IntPtr.Zero){Marshal.FreeHGlobal(data);data=IntPtr.Zero;}
    }
}
