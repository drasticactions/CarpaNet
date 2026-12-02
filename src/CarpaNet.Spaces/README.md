# CarpaNet.Spaces

[![NuGet Version](https://img.shields.io/nuget/v/CarpaNet.Spaces.svg)](https://www.nuget.org/packages/CarpaNet.Spaces/) ![License](https://img.shields.io/badge/License-MIT-blue.svg)

![CarpaNet Logo](https://user-images.githubusercontent.com/898335/253740405-4b0ae177-cc49-4c26-b6b0-ab8e835a0e62.png)

CarpaNet.Spaces adds atproto permissioned spaces to CarpaNet.

This library is experimental and not stable. Expect issues and bugs!

The package contains no lexicon types. Add the `com.atproto.space.*` lexicons to your project, implement `ISpaceBindings` with the generated types, and send requests through `SpaceATProtoClient`. It obtains and renews space credentials, signs requests, and checks each response against its host's MAC.

```csharp
using var space = new SpaceATProtoClient(client, spaceUri, new SpaceBindings(jsonOptions));
var record = await space.ComAtprotoSpaceGetRecordAsync(new GetRecordParameters { /* ... */ });
```

See the [Spaces documentation](https://github.com/drasticactions/carpanet/blob/develop/docs/docs/spaces.md) and `samples/SpacesSample`.
