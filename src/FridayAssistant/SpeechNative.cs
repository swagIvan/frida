using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FridayAssistant;

// Vosk 0.3.38's managed Windows bindings marshal grammar strings using ANSI.
// Explicit UTF-8 is essential for Russian phrase grammars and Unicode paths.
internal sealed class SpeechModel : SafeHandleZeroOrMinusOneIsInvalid
{
    public SpeechModel(string path) : base(true)
    {
        // Vosk uses narrow filesystem APIs on Windows. An ASCII relative path
        // lets Windows resolve the model under a portable folder with a Unicode name.
        string relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), path);
        SetHandle(SpeechNative.vosk_model_new(relative.All(char.IsAscii) ? relative : path));
        if (IsInvalid) throw new InvalidOperationException("Не удалось загрузить русскую модель Vosk.");
    }
    protected override bool ReleaseHandle() { SpeechNative.vosk_model_free(handle); return true; }
    public bool ContainsWord(string word) => SpeechNative.vosk_model_find_word(this,word)>=0;
}

internal sealed class SpeechDecoder : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly SpeechModel _model;
    public SpeechDecoder(SpeechModel model, string? grammar = null) : base(true)
    {
        _model = model;
        SetHandle(grammar is null ? SpeechNative.vosk_recognizer_new(model,16000) : SpeechNative.vosk_recognizer_new_grm(model,16000,grammar));
        if (IsInvalid) throw new InvalidOperationException("Не удалось создать распознавание Vosk.");
    }
    public void SetMaxAlternatives(int count) => SpeechNative.vosk_recognizer_set_max_alternatives(this,count);
    public void SetWords(bool value) => SpeechNative.vosk_recognizer_set_words(this,value?1:0);
    public bool AcceptWaveform(byte[] data,int count)
    {
        int result=SpeechNative.vosk_recognizer_accept_waveform(this,data,count);
        if(result<0)throw new InvalidOperationException("Ошибка обработки звукового потока Vosk.");
        return result!=0;
    }
    public string Result() => Marshal.PtrToStringUTF8(SpeechNative.vosk_recognizer_result(this)) ?? "{}";
    public string PartialResult() => Marshal.PtrToStringUTF8(SpeechNative.vosk_recognizer_partial_result(this)) ?? "{}";
    public string FinalResult() => Marshal.PtrToStringUTF8(SpeechNative.vosk_recognizer_final_result(this)) ?? "{}";
    public void Reset() => SpeechNative.vosk_recognizer_reset(this);
    protected override bool ReleaseHandle() { SpeechNative.vosk_recognizer_free(handle); GC.KeepAlive(_model); return true; }
}

internal static class SpeechNative
{
    private const string Library="libvosk";
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr vosk_model_new([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern void vosk_model_free(IntPtr model);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern int vosk_model_find_word(SpeechModel model,[MarshalAs(UnmanagedType.LPUTF8Str)] string word);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr vosk_recognizer_new(SpeechModel model,float rate);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr vosk_recognizer_new_grm(SpeechModel model,float rate,[MarshalAs(UnmanagedType.LPUTF8Str)] string grammar);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern void vosk_recognizer_set_max_alternatives(SpeechDecoder recognizer,int count);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern void vosk_recognizer_set_words(SpeechDecoder recognizer,int words);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern int vosk_recognizer_accept_waveform(SpeechDecoder recognizer,byte[] data,int count);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr vosk_recognizer_result(SpeechDecoder recognizer);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr vosk_recognizer_partial_result(SpeechDecoder recognizer);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr vosk_recognizer_final_result(SpeechDecoder recognizer);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern void vosk_recognizer_reset(SpeechDecoder recognizer);
    [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern void vosk_recognizer_free(IntPtr recognizer);
}
