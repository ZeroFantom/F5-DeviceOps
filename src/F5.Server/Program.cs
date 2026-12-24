#if F5_LINUX_UNIFIED
await LinuxRun.Dispatch(args, ServerStartup.RunAsync);
#else
await ServerStartup.RunAsync(args);
#endif
