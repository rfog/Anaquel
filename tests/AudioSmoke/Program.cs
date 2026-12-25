using System;
using System.IO;
using System.Threading;
using Anaquel.Ai;
using Anaquel.Audio;

// Usage: AudioSmoke <input audio> <output folder> <language> [llmUrl model]
static class Program
{
    static int Main(string[] args)
    {
        var tools = AudioTools.Locate(Path.Combine(Path.GetTempPath(), "audiosmoke-data"), "", "ggml-large-v3-turbo.bin");
        Console.WriteLine("ffmpeg=" + tools.Ffmpeg + " deep=" + tools.DeepFilter + " model=" + tools.ModelPath + " exists=" + tools.ModelExists);
        ILlmClient llm = null; string model = null;
        if (args.Length >= 5) { llm = LlmClientFactory.Create(LlmClientFactory.LmStudio, args[3], null); model = args[4]; }

        var job = new AudioJobOptions
        {
            InputPath = args[0], TempRoot = Path.Combine(args[1], "tmp"), Tools = tools, CleanNoise = true, Transcribe = true,
            Summarize = llm != null, OutputFolder = args[1], Language = args[2], Llm = llm, LlmModel = model, Temperature = 0.3,
            OutputWritten = p => Console.WriteLine("WRITTEN " + p),
        };
        Directory.CreateDirectory(job.TempRoot);
        var progress = new Progress<AudioProgress>(p => { });
        var result = AudioPipeline.RunAsync(job, progress, Console.WriteLine, CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine("OK " + string.Join(", ", result.Outputs));
        return 0;
    }
}
