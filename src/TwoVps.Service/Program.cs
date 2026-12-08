using TwoVps.Service;

// Служба Windows «TwoVps». Запускается диспетчером служб; при ручном запуске работает как обычная программа (для отладки).
// Установщик при удалении программы вызывает «TwoVps.Service.exe --remove-filters», чтобы не оставить интернет закрытым.
if (args is ["--remove-filters"]) { Wfp.Remove(); return; }

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "TwoVps");
builder.Services.AddSingleton<Log>();
builder.Services.AddSingleton<SingBoxHost>();
builder.Services.AddSingleton<Controller>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<Controller>());
builder.Services.AddHostedService<PipeServer>();
builder.Logging.ClearProviders();
builder.Build().Run();
