using System.Runtime.CompilerServices;

// Disable legacy runtime marshalling across the entire interop assembly so all
// [LibraryImport] signatures are strictly blittable and source-generated at compile time.
[assembly: DisableRuntimeMarshalling]
