using LiteCut.Tests;

CoreTests.Register();
EditingTests.Register();
SequenceCompositionTests.Register();
MediaTests.Register();
PlaybackTests.Register();
PreviewSourceTests.Register();
WaveformTests.Register();
ExportTests.Register();
IntegrationTests.Register();
PrModelTests.Register();
return TestRunner.Run(args.FirstOrDefault());
