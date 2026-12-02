// Generates the Spaces fixture vectors.
//
// Usage:
//   npm install @atproto/space@0.1.0 @atproto/star@0.1.0 @atproto/oauth-scopes@0.6.0 \
//     @atproto/crypto @atproto/lex-cbor @atproto/lex-data   (in any directory)
//   NODE_MODULES=<that directory>/node_modules ATPROTO_COMMIT=<atproto commit> node gen.mjs
//
// Writes JSON to ../ (tests/CarpaNet.UnitTests/Spaces/fixtures). The checked-in JSON is the contract.

import { writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { dirname, join } from 'node:path'
import { fileURLToPath, pathToFileURL } from 'node:url'

const modules = process.env.NODE_MODULES
if (!modules) throw new Error('Set NODE_MODULES to a node_modules directory')
const require = createRequire(join(modules, 'noop.js'))
const load = (name) => import(pathToFileURL(require.resolve(name)).href)

const space = await load('@atproto/space')
const star = await load('@atproto/star')
const scopes = await load('@atproto/oauth-scopes')
const crypto = await load('@atproto/crypto')
const cbor = await load('@atproto/lex-cbor')
const data = await load('@atproto/lex-data')

const outDir = join(dirname(fileURLToPath(import.meta.url)), '..')
const version = (name) => require(join(dirname(require.resolve(name)), '..', 'package.json')).version
const hex = (b) => Buffer.from(b).toString('hex')
const b64 = (b) => Buffer.from(b).toString('base64')
const write = (name, value) =>
  writeFileSync(join(outDir, name), JSON.stringify(value, null, 2) + '\n')

const concat = async (gen) => {
  const chunks = []
  for await (const chunk of gen) chunks.push(chunk)
  return Buffer.concat(chunks)
}

// Fixed keys, so vectors are reproducible
const keyHex = (n) => n.toString(16).padStart(2, '0').repeat(32)
const keypair = async (n) => crypto.P256Keypair.import(keyHex(n), { exportable: true })
const keyInfo = (kp, n) => {
  const pub = crypto.parseDidKey(kp.did()).keyBytes
  return { d: keyHex(n), x: hex(pub.slice(1, 33)), y: hex(pub.slice(33, 65)), didKey: kp.did() }
}

// The JSON data model form of a lex value
const toJson = (v) => {
  if (v instanceof Uint8Array) return { $bytes: b64(v).replace(/=+$/, '') }
  if (data.isCid?.(v) || (v && typeof v === 'object' && v.asCID === v)) return { $link: v.toString() }
  if (Array.isArray(v)) return v.map(toJson)
  if (v && typeof v === 'object') return Object.fromEntries(Object.entries(v).map(([k, x]) => [k, toJson(x)]))
  return v
}

const SPACE = 'at:space/did:plc:authority/com.example.forum/general'
const REPO = 'did:plc:alice'

// ---- LtHash ----
{
  const sets = [
    [],
    ['a'],
    ['com.example.post/3jui7kd54zh2y/bafyreie5737gdxlw5i64vzichcalba3z2v5n6icifvx5xytvske7mr3hpm'],
    ['one', 'two', 'three'],
    Array.from({ length: 50 }, (_, i) => `com.example.thread/${i}/x`),
  ]
  const cases = sets.map((elements) => {
    const h = new space.LtHash()
    for (const e of elements) h.add(e)
    return { elements, state: b64(h.state()), digest: hex(h.digest()) }
  })
  const removal = new space.LtHash().add('x').add('y').remove('x')
  write('lthash.json', {
    cases,
    removal: { add: ['x', 'y'], remove: ['x'], state: b64(removal.state()), digest: hex(removal.digest()) },
    negative: { remove: ['z'], state: b64(new space.LtHash().remove('z').state()) },
  })
}

// ---- KEM ----
{
  const cases = []
  for (const [a, e] of [[1, 2], [3, 4], [0x11, 0x22]]) {
    const author = await keypair(a)
    const ephemeral = await keypair(e)
    const sharedSecret = space.decapsulate(author, ephemeral.did())
    cases.push({ author: keyInfo(author, a), ephemeral: keyInfo(ephemeral, e), keyShare: ephemeral.did(), sharedSecret: hex(sharedSecret) })
  }
  write('kem.json', { cases })
}

// ---- MAC ----
{
  const ephemeral = await keypair(5)
  const keyShare = ephemeral.did()
  const sharedSecret = new Uint8Array(32).map((_, i) => i + 1)
  const commit = {
    ver: 1,
    repo: REPO,
    space: SPACE,
    rev: '3mwcj3b6uak2f',
    data: new Uint8Array(32).map((_, i) => 255 - i),
  }

  const commitRequest = space.formatMacRequest(space.COMMIT_MAC_PROFILE, keyShare)
  const commitParsed = space.parseMacRequest(commitRequest, space.COMMIT_MAC_PROFILE)
  const commitHeaders = space.createCommitMacHeaders(commit, { ...commitParsed, sharedSecret }).headers

  const recordUri = `${SPACE}/${REPO}/com.example.post/3jui7kd54zh2y`
  const record = await space.serializeRecord('com.example.post', '3jui7kd54zh2y', {
    $type: 'com.example.post',
    text: 'hello',
    count: 3,
    blob: new Uint8Array([1, 2, 3]),
  })
  const recordRequest = space.formatMacRequest(space.RECORD_MAC_PROFILE, keyShare)
  const recordParsed = space.parseMacRequest(recordRequest, space.RECORD_MAC_PROFILE)
  const recordHeaders = space.createRecordMacHeaders(recordUri, record.cid, { ...recordParsed, sharedSecret }).headers

  write('mac.json', {
    keyShare,
    sharedSecret: hex(sharedSecret),
    commit: {
      value: { ...commit, data: hex(commit.data) },
      request: commitRequest,
      signatureParams: commitParsed.signatureParams,
      headers: commitHeaders,
    },
    record: {
      uri: recordUri,
      cid: record.cid.toString(),
      value: toJson(cbor.decode(record.bytes)),
      request: recordRequest,
      headers: recordHeaders,
    },
  })
}

// ---- Credential signatures ----
{
  const kp = await keypair(6)
  const authorization = 'Atproto-Space-Credential eyJhbGciOiJFUzI1NiJ9.e30.c2ln'
  const audience = 'did:plc:alice'
  const { headers } = await space.createSpaceSigHeaders({ authorization, audience, keypair: kp })
  write('http-signature.json', { key: keyInfo(kp, 6), authorization, audience, headers })
}

// ---- Tokens ----
{
  const issuer = await keypair(7)
  const bound = await keypair(8)
  const delegation = await space.createDelegationToken({
    iss: 'did:plc:alice',
    sub: SPACE,
    aud: space.spaceHostAud('did:plc:authority'),
    keypair: issuer,
  })
  const credential = await space.createSpaceCredential({
    iss: 'did:plc:authority',
    sub: SPACE,
    keyId: bound.did(),
    keypair: issuer,
  })
  const attestation = await space.createClientAttestation({
    clientId: 'https://app.example/client-metadata.json',
    aud: space.spaceHostAud('did:plc:authority'),
    kid: 'key-1',
    keypair: issuer,
  })
  const unsigned = space.buildClientAttestation({
    clientId: 'https://app.example/client-metadata.json',
    aud: space.spaceHostAud('did:plc:authority'),
    kid: 'key-1',
  })
  write('tokens.json', {
    issuer: keyInfo(issuer, 7),
    bound: keyInfo(bound, 8),
    delegation: { jwt: delegation, payload: space.parseSpaceToken('delegation', delegation).payload },
    credential: { jwt: credential, payload: space.parseSpaceToken('credential', credential).payload },
    attestation: { jwt: attestation, payload: space.parseSpaceToken('clientAttestation', attestation).payload },
    unsignedAttestation: { header: unsigned.header, payloadKeys: Object.keys(unsigned.payload).sort() },
  })
}

// ---- STAR ----
{
  const records = []
  for (const [collection, rkey, value] of [
    ['com.example.post', '3jui7kd54zh2y', { $type: 'com.example.post', text: 'first' }],
    ['com.example.post', '3jui7kd54zh2z', { $type: 'com.example.post', text: 'second', tags: ['a', 'b'] }],
    ['com.example.thread', 'general', { $type: 'com.example.thread', title: 'hi', data: new Uint8Array([9, 8]) }],
  ]) {
    records.push(await space.serializeRecord(collection, rkey, value))
  }
  const repoCommit = space.RepoCommit.fromRecords(records)
  const commit = repoCommit.toCommit({ space: SPACE, repo: REPO, rev: '3mwcj3b6uak2f' })
  const repoStar = await concat(space.writeRepoStar(commit, records))

  const emptyCommit = new space.RepoCommit().toCommit({ space: SPACE, repo: REPO, rev: '3mwcj3b6uak2f' })
  const emptyStar = await concat(space.writeRepoStar(emptyCommit, []))

  const generic = await concat(
    star.writeStar({ $type: 'com.example.test', n: 1 }, [
      { key: new Uint8Array([1]), value: new Uint8Array(200).fill(7) },
      { key: new TextEncoder().encode('k'), value: new Uint8Array() },
    ]),
  )

  write('star.json', {
    repo: {
      star: b64(repoStar),
      commit: { ...commit, data: hex(commit.data) },
      state: b64(repoCommit.setHash.state()),
      records: records.map((r) => ({
        collection: r.collection,
        rkey: r.rkey,
        cid: r.cid.toString(),
        value: toJson(cbor.decode(r.bytes)),
      })),
    },
    emptyRepo: { star: b64(emptyStar), commit: { ...emptyCommit, data: hex(emptyCommit.data) } },
    generic: { star: b64(generic), metaType: 'com.example.test', pairs: [{ key: '01', valueLength: 200 }, { key: hex(new TextEncoder().encode('k')), valueLength: 0 }] },
  })
}

// ---- space: scopes ----
{
  const inputs = [
    'space:com.example.forum',
    'space:com.example.forum?authority=*',
    'space:com.example.forum?authority=*&action=read',
    'space:com.example.forum?authority=*&action=read_self',
    'space:*?authority=*&action=read_self',
    'space:com.example.forum?authority=did:plc:owner&skey=default&action=read',
    'space:com.example.forum?collection=com.example.b&collection=com.example.a',
    'space:com.example.forum?collection=com.example.a&collection=*',
    'space:com.example.forum?action=delete&action=create',
    'space:com.example.forum?action=read&action=read_self',
    'space:com.example.forum?manage=update&manage=create',
    'space:com.example.forum?authority=self&skey=*',
    'space:?authority=*',
    'space:notansid',
    'space:com.example.forum?action=write',
    'space:com.example.forum?authority=alice.test',
    'space:com.example.forum?skey=a/b',
    'space:com.example.forum?unknown=1',
    'space:com.example.forum?spaceType=com.example.other',
    'space?spaceType=com.example.forum&authority=*',
    'repo:com.example.forum',
  ]
  const parse = inputs.map((input) => {
    const p = scopes.SpacePermission.fromString(input)
    return { input, output: p ? p.toString() : null }
  })

  const ref = { spaceType: 'com.example.forum', authority: 'did:plc:owner', skey: 'default' }
  const targets = [
    { ...ref, action: 'read' },
    { ...ref, action: 'read_self' },
    { ...ref, action: 'create', collection: 'com.example.post' },
    { ...ref, action: 'create', collection: '*' },
    { ...ref, action: 'delete', collection: 'com.example.post' },
    { ...ref, manage: 'update' },
    { ...ref, authority: 'did:plc:other', action: 'read' },
    { ...ref, spaceType: 'com.example.other', action: 'read' },
    { ...ref, skey: 'other', action: 'read' },
  ]
  const grants = [
    'space:com.example.forum',
    'space:com.example.forum?authority=*',
    'space:com.example.forum?authority=*&action=read_self',
    'space:com.example.forum?authority=did:plc:owner&collection=com.example.post',
    'space:com.example.forum?authority=did:plc:owner&collection=*&action=create',
    'space:*?authority=*&skey=default&action=read',
    'space:com.example.forum?authority=did:plc:owner&manage=update',
  ]
  const matches = []
  for (const scope of grants) {
    const p = scopes.SpacePermission.fromString(scope)
    for (const target of targets) matches.push({ scope, target, expected: p.matches(target) })
  }
  const needed = targets.map((target) => ({ target, scope: scopes.SpacePermission.scopeNeededFor(target) }))
  write('space-permission.json', { parse, matches, needed })
}

// ---- Provenance ----
write('source.json', {
  atprotoCommit: process.env.ATPROTO_COMMIT ?? null,
  packages: Object.fromEntries(
    ['@atproto/space', '@atproto/star', '@atproto/oauth-scopes', '@atproto/crypto', '@atproto/lex-cbor', '@atproto/lex-data'].map((n) => [n, version(n)]),
  ),
})
