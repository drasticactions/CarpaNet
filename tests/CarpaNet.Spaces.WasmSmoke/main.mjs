import { dotnet } from './_framework/dotnet.js'

const { runMain } = await dotnet.create()
const code = await runMain()
process.exit(code)
