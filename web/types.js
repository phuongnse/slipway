// Makes the types of what the server sends and takes from its own description, so that nobody writes them a second time.
import { writeFile } from 'node:fs/promises'
import { text } from 'node:stream/consumers'
import { compile } from 'json-schema-to-typescript'

// OpenAPI keeps its types under another name than JSON Schema does.
const described = (await text(process.stdin)).replaceAll('#/components/schemas/', '#/$defs/')
const types = await compile({ $defs: JSON.parse(described).components.schemas }, 'Api', {
  additionalProperties: false,
  bannerComment: '// Made from the server by scripts/build.sh.',
  unreachableDefinitions: true,
})
await writeFile(new URL('src/server.ts', import.meta.url), types)
