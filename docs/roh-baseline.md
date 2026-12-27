# ROH-001 · Auditoria de 23/12/2026

Base master 5a9f6b34 (#56), branch ai/roh-001-baseline, Corona d96e0e57.
Inventário local com `git ls-files '*.csproj'` (46 arquivos, inclui projetos gerados),
`git ls-files '*.unity' '*.prefab'`, `git check-ignore -v` e `podman ps`.
Nenhuma instância ROH ativa no Podman no início. Não usar os bancos Nebula.

| Área | Evidência | Lacuna |
|---|---|---|
| CI | .github/workflows/dotnet-CI.yml usa checkout recursivo, SDK 10, matriz Debug/Release e remove MAUI da solução temporária | Execução local por projeto. Pipeline remoto e solução inteira não verificados |
| Backend | Gateway/Program.cs escuta 9001/9002. RealtimeIdentityService valida JWT e personagem. RealtimeConnectionManager inicializa sessão, GlobalChatService distribui mensagens. SavePosition usa PlayerValidPositionService e PositionRepository Mongo | compose.yml inclui PostgreSQL e Mongo, mas não Redis, registrado em ROH.Api.PlayerSync.State/Program.cs. O serviço de proximidade usa PlayersPersistenceService em memória. Redis não participa do caminho testado |
| Mundo | ROH.Service.World.csproj referencia Contracts e StandardModels, sem implementação C# rastreada no projeto | Estender esse projeto para 004. Modelos de inventário e status no cliente não comprovam gameplay |
| Cliente | ProjectVersion 6000.6.7f1, HDRP 17.6.0, Test Framework 1.7.0. Assets/_ROH contém ApiLoginService, ApiCharacterService, WebSocketService, GlobalChatController e RemotePlayerInterpolator | InitialConfiguration aponta por padrão para gateway externo. Configurar endpoints locais antes do playtest. Sem testes próprios de Unity identificados ou build CLI confirmado |
| Assets | EditorBuildSettings lista Login e MainWorld. As duas cenas existem localmente. 810 prefabs locais em Assets | Zero cenas e só Updater.prefab rastreados. .gitignore exclui cenas. Falta definir distribuição autorizada de assets e catálogo estável antes de reproduzir o cliente em checkout limpo |
| WorldBuilder | Packages/manifest.json referencia o UPM local. Editor/WorldBuilderGenerator.cs contém Generate, ApplyToExistingTerrains, árvores, rios, cavernas e BuildNavMesh. WorldBuilderProfile.chunkSize padrão 512 | Autoria de Editor. Validar bordas, colliders, NavMesh e custo de streaming em execução |
| Launcher | Application.Tests e build de UI/ROH.Launcher.Avalonia passaram | Sem execução gráfica, atualização real ou teste MAUI |

## Reprodução na raiz

Logs locais em /tmp são transitórios. SDK usado 10.0.401 via global.json.

```bash
export PATH="$HOME/.dotnet:$PATH"
git submodule update --init --recursive
dotnet test src/Test/ROH.Test > /tmp/roh-ROH.Test.log 2>&1
dotnet test src/Launcher/Application.Tests > /tmp/roh-Application.Tests.log 2>&1
dotnet build src/Launcher/UI/ROH.Launcher.Avalonia -c Release > /tmp/roh-avalonia.log 2>&1
~/Unity/Hub/Editor/6000.6.7f1/Editor/Unity -batchmode -nographics -projectPath "$PWD/src/Unity/ReignOfHumanae.Unity" -runTests -testPlatform EditMode -testResults /tmp/roh-edit.xml -logFile /tmp/roh-edit.log
```

Baseline Debug antes das mudanças deu 114/114 e 2/2, Avalonia sem erros ou avisos.
Unity saiu com 198, “No valid Unity Editor license found”. Nenhum resultado EditMode.
Ativar licença na estação, repetir e executar PlayMode com log e XML próprios. HDRP exige validação gráfica.
NuGet apontou NU1903 em AutoMapper e Microsoft.Bcl.Cryptography e NU1902 em Microsoft.AspNetCore.WebUtilities. Revisar dependências antes de release.

## ROH-002 · Integração do backend

Com Podman, OpenSSL e SDK no PATH, executar em sequência na raiz.

```bash
dotnet restore src/Test/ROH.Test
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug > /tmp/roh-new-Debug.log 2>&1
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release > /tmp/roh-new-Release.log 2>&1
dotnet test src/Launcher/Application.Tests --no-restore -c Release > /tmp/roh-launcher-release.log 2>&1
```

Resultados em 23/12/2026 na branch ai/roh-001-baseline com mudanças locais.
Debug e Release passaram 129/129 tanto antes quanto depois do reinício, sem testes
ignorados. Launcher Release passou 2/2. `git diff --check` passou.

O script cria PostgreSQL 16 e MongoDB 7.0 descartáveis em loopback, com bancos separados
para contas, personagens, tempo real e mundo. Credenciais de teste são geradas por execução.
Sem as variáveis do script, os testes de integração ficam explicitamente ignorados.
Com `--restart`, a segunda execução recupera os dados da primeira em processos novos
depois de reiniciar os dois contêineres. A primeira execução já testa reconexão sem reinício.

Antes de isolar o diretório temporário, Release deu 118/121 (/tmp/roh-final.log).
Três testes GameVersionFileServiceTest usavam o caminho de contêiner
/app/ROH/updateFiles/_uploadTemp em uma estação sem /app. Cada teste agora limpa seu
próprio diretório. Caminhos padrão do serviço preservados.

RealtimeSmokeTests usa servidores Kestrel locais com o endpoint Login da API, migrações
EF, UserService, repositórios de personagens e RealtimeIdentityService. Verifica senha
incorreta, login por nome e e-mail, JWT, rejeição de personagem alheio, dois WebSockets,
MessagePack, entrega do chat e histórico. A criação e a seleção usam o repositório.
NearbyPlayerPublisher executa ciclos reais via gRPC, inclusive a remoção do vizinho
após desconexão. O teste hospeda os componentes em portas efêmeras, sem carregar
o roteamento externo, certificados, temporizador do worker ou as cenas Unity.

O teste reproduziu uma primeira posição de 500 m aceita a partir da origem.
O Gateway agora confere o deslocamento inicial com a posição enviada ao cliente e
preserva o mundo restaurado. SavePosition consulta Mongo ao perder o estado em memória.
Ao retomar após uma pausa, limita o tempo creditado à janela existente de 0,5 s a 12 m/s.
Um salto de 99 m foi rejeitado e um passo de 1 m aceito após 600 ms. A gravação final
ao sair preservou X = -2. A proximidade filtra o mundo antes de limitar os resultados.

Ainda faltam playtest com dois clientes Unity, interpolação visual, configuração real
da pilha e tratamento de correção do cliente após rejeição. O primeiro mundo de um
personagem sem gravação ainda vem da consulta sanitizada. Antes de liberar múltiplos
mundos, vincular admissão e transferências a uma regra de servidor. O serviço gRPC
interno pressupõe entrada pelo Gateway. Nenhuma porta ou mensagem pública mudou.

## ROH-003 · Contratos

WorldManifest e PrefabCatalog em ROH.StandardModels/World usam .NET Standard 2.1 e
chaves MessagePack fixas. Origem X/Z (0,0) em metros. Índice por piso, intervalo fechado
à esquerda e aberto à direita. Coordenada local é global menos índice vezes tamanho.
Mudança de mundo, base, gerador, seed, tamanho ou catálogo invalida a reutilização da base.
Os 12 testes de contratos cobrem negativos, bordas, 256/512, versões, serialização,
IDs duplicados, caminhos de arquivo, dimensões inválidas e referências ausentes.
IDs de teste usam até 64 letras minúsculas, dígitos, hífen ou sublinhado. Dimensões
em metros, pivô no centro da base. Validar catálogo real, origem e IL2CPP no Editor.

## ROH-004 · Persistência isolada

ROH.Service.World/State/ChunkRepository usa a versão de MongoDB.Driver já adotada
no projeto. Cada documento de world_chunks tem chave composta por mundo, versão base,
X e Z. O repositório rejeita metadados incompatíveis, duplicatas de GUID no chunk,
prefabs desconhecidos e limites atravessando a borda. Criação exclusiva na revisão
zero e substituição condicional por revisão evitam sobrescrever o vencedor concorrente.
O teto inicial de 1024 objetos é um limite técnico de teste, sem medição de desempenho.
Apenas objetos alinhados aos eixos e contidos em um chunk. Não expor TrySaveAsync
diretamente a clientes ou NPCs. PostgreSQL permanece responsável por economia e propriedade.

`bash scripts/roh-world-restart.sh --no-restore` permite repetir a suíte de mundo.
Em (-1,0), duas gravações disputaram a revisão 1 e uma venceu. O teste salvou a revisão 3,
reiniciou o Mongo e recuperou o mesmo objeto, com isolamento entre versões da base.
Próximo incremento ROH-005 é validar comandos tipados com identidade de servidor,
permissões, idempotência durável, registro de alterações e recuperação de lacunas.
Planejar atomicidade antes de custos, exclusões ou operações multichunk.

## ROH-005 · Colocação e sincronização de um chunk em sandbox

Branch `ai/roh-005-chunk-sync`, criada sobre 5a9f6b34 com as mudanças locais de 001–004.
O host de teste instancia `RealtimeChunkSandbox` com o registro de sessões do Gateway.
A cada chamada o adaptador confere a conexão atual, extrai personagem e mundo da
sessão e encaminha a operação a `ChunkSandbox`. O servidor atribui um dono e leitores
ao lote. O comando contém ID de mutação, revisão esperada, prefab e coordenadas locais X/Z.
A altura é zero no lote plano. As peças são alinhadas aos eixos e podem encostar.
O servidor rejeita área sobreposta, peça fora dos limites, catálogo ou manifesto
incompatível e personagem sem permissão. O limite local é de 16 consultas e comandos
somados por segundo por personagem e instância do lote.

A primeira colocação promove o documento do esquema 1 ao 2 ou cria diretamente o esquema 2.
Uma escrita condicional em `world_chunks` acrescenta a peça, avança a revisão e registra
o ID da mutação, personagem, objeto, nova revisão e hora UTC. O escopo do ID é o chunk
na versão base daquele mundo. Uma repetição idêntica recupera o ID e a revisão originais,
mesmo depois de outras escritas ou de um reinício. Reutilizar o ID com outro conteúdo
válido é rejeitado. Após conflito, consultar o estado antes de emitir novo comando.
O importador `TrySaveAsync` não substitui documentos com histórico. Leitores antigos
precisam ser atualizados antes de usar o esquema 2. Não houve migração em produção.

A consulta sem revisão recebe um snapshot. Com revisão conhecida, o serviço retorna
apenas as adições contíguas (até 32), indica que nada mudou ou devolve o snapshot
se faltar histórico, se a lacuna for maior ou se a revisão informada estiver adiantada.
`ChunkReplica` em .NET Standard 2.1 valida o lote antes de publicá-lo, ignora revisões
repetidas ou antigas e pede um snapshot para recuperar lacunas. Descartar a réplica
quando mudar a base ou se o servidor confirmar restauração a uma revisão anterior.
O teto de 1024 objetos limita também o histórico de adições. Ainda se lê o documento
inteiro por consulta. Medir custo e definir orçamento de transporte antes de ampliar.

O teste de dois clientes usa login, JWT e WebSockets reais para estabelecer sessões.
As operações de mundo usam o adaptador em processo e duas réplicas em memória.
Nenhuma mensagem de mundo foi transmitida pelo socket. Pendente aprovação do protocolo
para ligar consulta e colocação ao transporte, testar o limite de bytes e a reconexão
com cliente Unity. O sandbox usa permissões locais, sem terreno real, débito, remoção,
operação multichunk ou registro no host de produção.

### Validação local

Com SDK .NET 10, Podman e OpenSSL na estação de desenvolvimento, executar na raiz.

```bash
export PATH="$HOME/.dotnet:$PATH"
git submodule update --init --recursive
dotnet restore src/Test/ROH.Test -m:1 --force > /tmp/roh-005-nuget.log 2>&1
dotnet build src/Test/ROH.Test --no-restore -m:1 > /tmp/roh-005-replica-build.log 2>&1
bash scripts/roh-world-restart.sh --no-build -c Debug > /tmp/roh-005-world-final.log 2>&1
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug > /tmp/roh-005-Debug-final.log 2>&1
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release > /tmp/roh-005-Release-final.log 2>&1
dotnet test src/Launcher/Application.Tests --no-restore -c Release > /tmp/roh-005-launcher-final.log 2>&1
git diff --check
```

Em 23/12/2026 passaram 19/19 testes de mundo em Debug antes e depois de reiniciar o MongoDB.
Na suíte completa passaram 135/135 em Debug e 135/135 em Release, em ambas as fases de cada
execução. Launcher Release passou 2/2. Nenhum teste ignorado. Os testes confirmaram uma única
gravação para duas cópias do comando, um vencedor para duas operações diferentes na mesma
revisão, recuperação do ID original após reinício, rejeição de histórico inconsistente e
convergência das réplicas do dono e do leitor. A sessão anterior perdeu acesso após reconexão.

O sandbox de execução bloqueou inicialmente o socket do VSTest, o Podman e a consulta de
alertas do NuGet. Os comandos de integração e o restore foram repetidos fora dessa restrição.
Permanecem os avisos de dependências NU1902 e NU1903 da auditoria inicial. Não foi executado
o Unity nesta etapa.

## ROH-005 · Transporte isolado

Em 23/12/2026 o teste de integração passou a enviar colocação, consulta e respostas
por WebSocket/MessagePack. O host de teste injeta `ChunkSmokeTransport` na conexão
autenticada. Os DTOs e os nomes de eventos experimentais ficam no projeto de testes.
O Gateway padrão continua ignorando eventos desconhecidos. A exposição em desenvolvimento
aguarda decisão sobre o protocolo. A entrega usa consulta por revisão, sem assinatura
automática de alterações.

O teste começa com 512 peças de IDs de catálogo de 64 caracteres. O dono recebe o
snapshot de 513 objetos em três páginas após construir, e o leitor aplica um delta.
Ambos chegam à revisão 2. O teste verifica rejeição de gravação pelo leitor, chunk alheio,
mensagem acima de 1 KiB, reutilização do ID com novo conteúdo e revisão vencida.
A reconexão e o reinício recuperam o mesmo objeto. Cada envio usa o bloqueio do socket.
`ChunkTransfer` retém o lote até a última página, descarta respostas para outro pedido
e pede um snapshot se houver lacuna ou mudança de metadados. Descartar a transferência
interrompida ao perder conexão. Um teste serializa os quatro envelopes de um chunk
de 1024 objetos, com teto de 64 KiB por envelope.

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test --no-restore -c Debug --filter FullyQualifiedName~ChunkTransferTests
bash scripts/roh-realtime-smoke.sh --restart --no-build -c Debug --filter FullyQualifiedName~RealtimeSmokeTests
bash scripts/roh-realtime-smoke.sh --restart --no-build -c Debug
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
```

Resultados em `/tmp/roh-wire-focused.log` e `/tmp/roh-wire-all.log` com 7/7 testes
de transferência, 1/1 de integração nas duas fases e 142/142 em cada execução completa,
antes e depois dos reinícios, sem testes ignorados. A primeira compilação intermediária
iniciou antes de incluir ChunkTransfer e falhou com CS0103. A recompilação com a classe
incluída passou. Persistem os avisos NU1902 e NU1903.

## ROH-006 · Carregamento incremental de prefabs

`Assets/_ROH/World/ChunkPrefabLoader.cs` controla as instâncias de um único chunk
e versão de base na thread principal. O host deve fornecer as peças da réplica completa
já validada, inclusive após um delta. `SetView` compara o GUID, prefab e posição com
as instâncias existentes. Uma revisão mais nova substitui ações pendentes e conserva
objetos inalterados. Revisões antigas, coordenadas inválidas, IDs duplicados e prefabs
ausentes são rejeitados antes de mudar a fila. A revisão aceita pode estar à frente
da apresentação enquanto houver trabalho em `Pending`.

Criar um carregador com `UnityChunkPrefabs.Create`, as coordenadas, o tamanho em metros,
o mapa local de IDs aprovados para assets e um pai de escala unitária. O adaptador
valida um colisor sólido e ativo na hierarquia, instancia sem rotação em posição global
e desativa antes de destruir. Chamar `Process` com o orçamento restante por quadro.
Para sair, chamar `BeginUnload` e continuar processando até esvaziar a fila.
Usar um carregador novo na reentrada. O orçamento limita o número de operações com
objetos. O cálculo das diferenças ainda percorre a réplica completa.

### Validação em 23/12/2026

```bash
export PATH="$HOME/.dotnet:$PATH"
~/Unity/Hub/Editor/6000.6.7f1/Editor/Unity -batchmode -nographics -projectPath "$PWD/src/Unity/ReignOfHumanae.Unity" -runTests -testPlatform EditMode -testResults /tmp/roh-006-edit.xml -logFile /tmp/roh-006-edit.log
bash scripts/roh-unity-chunks.sh
dotnet test src/Test/ROH.Test --no-restore -c Debug --filter FullyQualifiedName~ChunkPrefabLoaderTests
bash scripts/roh-realtime-smoke.sh --restart --no-build -c Debug
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
dotnet test src/Launcher/Application.Tests --no-restore -c Release
```

O Editor 6000.6.7f1 aceitou a licença nessa execução. EditMode no projeto principal
saiu com código 0 e **zero testes descobertos**. O log registrou versões duplicadas
de System.IO.Pipelines. As alterações automáticas de Assembly-CSharp.csproj e
ProjectSettings.asset foram revertidas após inspeção. Nenhuma cena foi gravada.

O script de PlayMode monta um projeto temporário com os fontes puros do cliente e
as versões do Test Framework e da física do arquivo de lock. Requer Bash, Python 3
e o Editor instalado (variável UNITY opcional). O script rejeita XML ausente ou
menos de dois testes. Passaram 2/2 em `/tmp/roh-chunk-playmode.7nBio1ks/results.xml`,
com log em `editor.log` na mesma pasta. Um prefab de teste ocupou as duas margens
da borda X = 0. A física detectou os dois colisores e depois apenas o do chunk
ainda carregado. Objetos de cena e prefabs apenas com trigger foram recusados.

O smoke de rede usa dois clientes .NET e o mesmo fonte do carregador, com instâncias
em memória e orçamento de 16 operações por chamada. A validação PlayMode foi separada.
Faltam catálogo artístico aprovado, integração da rede ao ciclo da cena, seleção de
chunks por proximidade e dois clientes Unity simultâneos. HDRP, IL2CPP e desempenho
gráfico não foram validados.

Em `/tmp/roh-006-all.log` passaram os testes focados do carregador (2/2), a suíte
do backend (144/144 em Debug e Release, antes e depois de reiniciar os dois bancos)
e o launcher Release (2/2). Cada réplica gerou exatamente 513 instâncias em memória.
Descarregar uma preservou a outra. Nenhum teste .NET foi ignorado. Permanecem os
avisos NU1902 e NU1903.

### Streaming por proximidade em 23/12/2026

`ChunkInterest.ForPosition` converte uma posição global em um quadrado de chunks
ao redor do chunk atual, com `Math.Floor` também para coordenadas negativas,
raio limitado a 32 chunks e ordem determinística por X e depois Z. `ChunkStreamer<T>`
mantém um loader por chunk ativo, aplica a mesma réplica validada via `SetView` e
distribui o orçamento de operações entre os loaders. Ao trocar o interesse, o loader
removido entra em descarga; enquanto houver instâncias antigas, nenhum spawn novo é
processado, inclusive quando o mesmo chunk é reaberto durante a descarga. Repositórios
e coordenadas inválidas são rejeitados antes de alterar a coleção ativa.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug --filter "FullyQualifiedName~ChunkInterestTests|FullyQualifiedName~ChunkStreamerTests|FullyQualifiedName~ChunkPrefabLoaderTests"
bash scripts/roh-unity-chunks.sh
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
dotnet test src/Launcher/Application.Tests/ROH.Launcher.Application.Tests.csproj --no-restore -c Release
```

Os testes focados passaram (9/9). O PlayMode passou 3/3 no projeto temporário,
incluindo a remoção do colisor do chunk distante antes do spawn do chunk vizinho.
A suíte do backend passou 151/151 em Debug e Release, antes e depois de reiniciar
MongoDB e PostgreSQL; o launcher Release passou 2/2. Nenhum teste foi ignorado.
Continuam pendentes o catálogo artístico aprovado, a ligação ao ciclo de rede e à
cena `MainWorld`, a habilitação das mensagens no Gateway de desenvolvimento e a
execução de dois clientes Unity simultâneos. A cena principal é ignorada pelo
Git e não foi editada.

### Transporte no Gateway de desenvolvimento em 23/12/2026

O bloco `ChunkSandbox` só é lido e registrado quando o ambiente é `Development` e
`Enabled` é verdadeiro. Fora disso o Gateway ignora a seção e mantém o caminho
padrão sem `IRealtimeSandboxHandler`. O `appsettings.Development.json` traz a seção
desabilitada, sem dono configurado e com um prefab apenas para o lote de teste.
O `ChunkSandboxHandler` reutiliza os controles de sessão, autorização, idempotência,
revisão e paginação já validados; eventos `Smoke.Sync`, `Smoke.Place`, `Smoke.Page`
e `Smoke.Receipt` permanecem experimentais e fora do catálogo público de eventos.
Cada resposta é verificada contra o teto de 64 KiB e lotes malformados viram
`ChunkStatus.Invalid`.

Os DTOs de transporte saíram do projeto de testes para
`ROH.StandardModels/World/ChunkMessages.cs`, mantendo as chaves MessagePack fixas.
O teste de integração com dois WebSockets autenticados agora usa o handler do
Gateway, incluindo snapshot paginado, delta, repetição após reconexão e reinício,
rejeição de permissão, chunk incompatível, payload inválido e conflito de revisão.
Os testes de opções e de resolução do `RealtimeConnectionManager` sem o handler
cobrem o caminho padrão.

```bash
export PATH="$HOME/.dotnet:$PATH"
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
dotnet test src/Launcher/Application.Tests --no-restore -c Release
bash scripts/roh-unity-chunks.sh
```

Em 23/12/2026 passaram 156/156 testes do backend em Debug e 156/156 em Release,
antes e depois de reiniciar MongoDB e PostgreSQL. O launcher Release passou 2/2 e
o PlayMode isolado passou 3/3. Nenhum teste foi ignorado. Continuam pendentes o
catálogo artístico aprovado, a ligação do cliente Unity à cena/rede e a execução
de dois clientes Unity simultâneos; a cena `MainWorld` é ignorada pelo Git e não
foi editada.

### Cliente de chunks e ponte realtime em 23/12/2026

`ChunkClientSession<T>` monta respostas paginadas de snapshot e delta, valida
ordem, revisão, limites, IDs e o teto de 64 KiB antes de publicar a visão completa
no `ChunkStreamer<T>`. Lacunas de delta, páginas inconsistentes e revisões
divergentes retornam `NeedsSnapshot` sem tocar na visão anterior. Um snapshot
vazio na revisão zero agora é aceito pelo loader e pode receber delta na revisão
seguinte. No descarregamento, o interesse removido cancela pedidos e aposenta o
loader correspondente.

`ChunkRealtimeClient<T>` é independente do transporte: enfileira pedidos
`Smoke.Sync` com o DTO MessagePack fixo, consome apenas eventos `Smoke.Page`,
limita resincronizações automáticas a três tentativas por chunk, preserva o
interesse desejado entre quedas e pede snapshots novos na reconexão, descartando
respostas antigas e drenando as instâncias com `Process`. O codec usa as mesmas
chaves e a mesma validação de payload do Gateway de desenvolvimento.

`ChunkRealtimeSocket<T>` liga o cliente ao `WebSocketService` já autenticado sem
alterar a cena: assina conexão, desconexão e mensagens, envia os pedidos pelo
mesmo socket e marshala as mutações de estado para a thread principal do Unity.
O hospedeiro deve chamar `Tick` uma vez por quadro na thread principal. O catálogo
artístico aprovado e o bootstrap da cena continuam dependendo de decisão do
responsável; nenhum prefab ou ID de produção foi inventado.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug --filter "FullyQualifiedName~ChunkRealtimeClientTests|FullyQualifiedName~ChunkClientSessionTests|FullyQualifiedName~ChunkPrefabLoaderTests"
bash scripts/roh-unity-chunks.sh
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
dotnet test src/Launcher/Application.Tests/ROH.Launcher.Application.Tests.csproj --no-restore -c Release
```

Os 16 testes focados passaram. O PlayMode isolado passou 4/4, incluindo a sessão
paginada alimentando loaders e colisores reais do Unity. O projeto Unity principal
compilou em batch mode com saída 0 e sem erros CS (o `Assembly-CSharp.csproj`
regenerado não foi mantido no diff). O backend passou 170/170 em Debug e 170/170
em Release, antes e depois de reiniciar MongoDB e PostgreSQL; o launcher Release
passou 2/2. Nenhum teste foi ignorado. Permanecem os avisos NU1902 e NU1903 e a
ligação da cena/prefabs aprovados e de dois clientes Unity simultâneos.

### Patches de terreno e rollback em 23/12/2026

`TerrainPatches.cs` define `TerrainPatchSpec`, áreas de altura, paint, holes e
detalhes, comandos, recibos e `TerrainTileState`. O `TerrainStateCodec` serializa
o estado em blob little-endian determinístico com cabeçalho versionado, limite de
12 MiB, validação de dimensões e SHA-256. Os construtores de área copiam os arrays;
o `TerrainPatchEngine` valida limites, faixas de altura, holes binários, camadas,
revisão esperada, quantidade de células e aplica todas as edições em uma cópia
antes de publicar o novo estado, sem alterar a base.

O `TerrainRepository` persiste uma revisão completa por documento na coleção
MongoDB `world_terrain`, com chave mundo/versão base/X/Z/revisão e índice único
por mutação. Cada documento guarda o spec codificado, hash e bytes do estado,
autor, tipo, revisão esperada e alvo de rollback. Leituras validam esquema,
versão do gerador, seed, tamanho do chunk, versão do catálogo, hash do estado e
recusam histórico corrompido. Rollback cria uma nova revisão apontando para a
revisão alvo, inclusive a revisão zero (base determinística), sem deletar ou
reescrever documentos anteriores; outra versão base usa outro namespace.

O `TerrainSandbox` expõe `ApplyAsync` e `RollbackAsync` por chunk: exige dono
autenticado na sessão e endereço compatível, limita a 16 operações por segundo,
rejeita comandos inválidos antes de ler o armazenamento, trata repetição pelo
`MutationId`, detecta reutilização do ID com comando diferente, conflitos de
revisão concorrente e alvo inexistente. Patches aplicam sobre o estado da revisão
atual (ou base na revisão zero) e rollback também pode voltar a revisão zero.
Testes cobrem codec, aplicação atômica das quatro camadas, limites, autenticação,
idempotência, corrida entre escritores, rollback preservando histórico, chunks de
objetos intactos, isolamento de versão base, hash adulterado e restart do Mongo.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
bash scripts/roh-world-restart.sh --no-restore -c Debug
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
dotnet test src/Launcher/Application.Tests/ROH.Launcher.Application.Tests.csproj --no-restore -c Release
```

A suíte de mundo passou 58/58 em Debug antes e depois de reiniciar o MongoDB e
os 9 testes focados de terreno passaram. O backend passou 179/179 em Debug e
179/179 em Release, antes e depois de reiniciar MongoDB e PostgreSQL; o launcher
Release passou 2/2. Nenhum teste foi ignorado. Permanecem os avisos NU1902/NU1903
e, fora do escopo deste incremento, o transporte/renderização Unity dos patches
de terreno, aplicação multi-chunk/streaming e integração visual com HDRP.

### Refatoração procedural do WorldBuilder em 24/12/2026

Reaproveitando o pacote `src/Unity/ROH.WorldBuilder`, a lógica matemática e de
planejamento foi extraída para `Runtime/Core` sem dependência de `UnityEngine`:
`WorldPrimitives`, `WorldSampler`, `WorldRoadPlanner`, `WorldBuildingPadPlanner`
e `WorldChunkPlanner`. Todos usam `#nullable enable` e coordenadas `double`,
mantendo bordas exatas entre chunks adjacentes inclusive em coordenadas
negativas.

`WorldBuilderProfile` e `WorldRegion` receberam apenas campos opcionais ao
final (`roadMaterial`, `roadTerrainLayer`, `buildingPadMarkerPrefab`, `roads`,
`buildingPads`, `chunksPerBatch`), preservando a serialização dos assets
existentes. `WorldBuilderGenerator` passou a delegar ruído, elevação, rios e
lagos ao `WorldSampler`, adicionou `PreviewRegion` (dry-run sem mutação de cena)
e `StartIncremental` (`IncrementalGenerationSession` com lote configurável,
cancelamento e Undo), além de criar malhas/colliders de estradas, pintura de
splatmap opcional e marcadores de building pads. `WorldBuilderWindow` ganhou
botões de preview e geração incremental.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug --filter "FullyQualifiedName~WorldBuilderCoreTests" -v minimal
# Unity 6000.6.7f1 batchmode em projeto temporário referenciando src/Unity/ROH.WorldBuilder
```

Os 10/10 testes `WorldBuilderCoreTests` passaram sem avisos CS nos novos
arquivos (determinismo, sensibilidade à seed, bordas em coordenadas negativas,
Noise/Island/Atoll/Archipelago, estradas com validação de inclinação, pads com
rejeição de conflitos e fila incremental/preview). O pacote compilou no Unity
6000.6.7f1 com 0 erros CS. Falta validação visual em cena HDRP com assets
artísticos aprovados.

### Pipeline de construção de jogador em 24/12/2026

`src/Common/ROH.StandardModels/World/BuildingContracts.cs` define os DTOs e
códigos de erro compartilhados (`Place`, `Remove`, `Repair`, `Upgrade`,
`BuildingActorRole`, `BuildingStatus`, `BuildingBlueprint`, `BuildingCommand`,
`BuildingReceipt` e `BuildingPreviewResult`). Em
`src/Service/ROH.Service.World/Building/`, `BuildingCatalog` vincula cada
blueprint ao `PrefabCatalog` aprovado, `MongoBuildingStore` persiste lotes
(`world_claims`), carteiras (`world_wallets`), estruturas com tombstone
(`world_structures`), revisões por chunk (`world_build_heads`) e recibos de
auditoria (`world_build_receipts`) com `WriteConcern.WMajority`.

`BuildingPipeline` implementa a validação autoritativa compartilhada entre
jogadores e NPCs: nega NPC sobre lote de jogador (`ProtectedZone`), verifica
alcance de interação, inclinação, bounds do chunk, ocupação, limite por lote,
revisão esperada, taxa (16 ops/s), idempotência, reuso de `MutationId`, débito
atômico com compensação em caso de conflito e reembolso parcial em remoção.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
bash scripts/roh-world-restart.sh -c Debug
```

A suíte `ROH.Test.World` passou 71/71 em Debug antes e depois de reiniciar o
MongoDB, incluindo persistência de estrutura, saldo e replay idempotente após
reinício. Faltam exposição no transporte de jogo e UI/ghost preview com prefabs
artísticos aprovados no Unity.

### Editor Bridge tipado em 24/12/2026

`src/Service/ROH.Service.World/Bridge/` adiciona `EditorBridgeContracts` e
`EditorBridgeDispatcher`: catálogo tipado separando ferramentas exclusivas de
desenvolvedor (`scene.save`, `navmesh.bake`, `game.build`) das ferramentas de
mundo compartilhadas (`asset.catalog`, `region.inspect`, `terrain.inspect`,
`prefab.place`, `world.rollback`). O despachante rejeita ferramentas
desconhecidas, parâmetros extras, tipos incorretos, valores fora de faixa,
path traversal (`..`, `/`, `\`), IDs fora do `PrefabCatalog` e chamadas de
`RuntimeNpc` para ferramentas de desenvolvedor, registrando tudo em auditoria
com suporte a `DryRun`.

No pacote UPM, `src/Unity/ROH.WorldBuilder/Editor/WorldBuilderEditorBridge.cs`
fornece `ExecuteFromCommandLine` para `-batchmode -executeMethod` com ações
`region.preview` e `region.generate`, paths restritos a `Assets/*.asset`,
relatório JSON opcional dentro do projeto ou diretório temporário e sem shell
ou compilação dinâmica.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug --filter "FullyQualifiedName~EditorBridgeTests" -v minimal
# Unity 6000.6.7f1 batchmode em projeto temporário referenciando src/Unity/ROH.WorldBuilder
```

Os 3/3 `EditorBridgeTests` passaram sem avisos CS e o pacote Unity compilou com
0 erros CS.

### Loop mínimo de gameplay em 24/12/2026

`src/Common/ROH.StandardModels/Gameplay/GameplayContracts.cs` define itens,
slots, drops, definições de missão e resultados de combate. Em
`src/Service/ROH.Service.World/Gameplay/`, `GameplayEngine` implementa a lógica
autoritativa no servidor (nunca confia em dano, HP, XP ou loot do cliente):
alcance melee, cooldown, recibos idempotentes, XP/level-up, loot determinístico,
equipamento de arma/armadura, consumível de cura, respawn por tempo e máquina
de estados de missão (`NotStarted -> Active -> ReadyToTurnIn -> Completed`).
`MongoGameplayStore` persiste personagens, criaturas e recibos com
`WriteConcern.WMajority`.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
bash scripts/roh-world-restart.sh -c Debug
```

A suíte `ROH.Test.World` passou 76/76 em Debug antes e depois de reiniciar o
MongoDB, confirmando persistência de XP, inventário, progresso da missão e
estado de criatura derrotada após reinício. Faltam exposição no transporte
realtime, HUD/animações no cliente Unity e balanceamento/lore canônicos.

### Demon Architect determinístico em 24/12/2026

`src/Service/ROH.Service.World/Architect/` introduz `ArchitectContracts`,
`DeterministicArchitectPlanner` e `ArchitectExecutor`. O planejador produz
planos determinísticos sem LLM nem rede, derivando `MutationId` por SHA-256 de
`(planId, seed, stepIndex)` para replay idempotente. O executor roteia todas
as etapas pela mesma `BuildingPipeline` dos jogadores, aplicando kill switch,
limite de operações, gate de aprovação humana acima do limiar em `LiveWorld`,
preview dry-run, rollback direcionado apenas às estruturas do plano e proteção
estrita de lotes de jogador (`ProtectedZone`).

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug --filter "FullyQualifiedName~DemonArchitectTests" -v minimal
```

Os 2/2 `DemonArchitectTests` passaram sem avisos CS.

### Adaptador LLM opt-in em 24/12/2026

`src/Service/ROH.Service.World/Architect/LlmArchitectPlanner.cs` adiciona a
interface `IArchitectModelClient`, o adaptador opcional
`OllamaArchitectModelClient` (desabilitado por padrão, sem ler segredos ou
tokens) e `LlmArchitectPlanner`, que trata a saída do modelo como não confiável:
valida JSON, catálogo aprovado, coordenadas finitas/limitadas e número máximo de
passos, aplica timeout, retries e orçamento por hora e faz fallback automático
para o `DeterministicArchitectPlanner` em qualquer falha ou desativação.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug --filter "FullyQualifiedName~LlmArchitectPlannerTests" -v minimal
```

Os 2/2 `LlmArchitectPlannerTests` passaram sem avisos CS.

### Arquitetos culturais e simulação offline em 24/12/2026

Os quatro perfis culturais (`Demon`, `Elven`, `Dwarven` e `Human`) reutilizam
exatamente o mesmo `DeterministicArchitectPlanner`, `ArchitectExecutor` e
`BuildingPipeline`, usando paletas distintas de prefabs e respeitando
territórios protegidos entre si e de jogadores (ROH-015).

Para ROH-016, `src/Service/ROH.Service.World/Simulation/LivingWorldSimulator.cs`
implementa `LivingWorldSimulator` e `MongoSettlementStore` (`WMajority`): ticks
abstratos idempotentes por `(settlementId, tickNumber)` que funcionam sem
jogadores online, Unity ou LLM, coletam recursos proporcionalmente aos
trabalhadores e aplicam reparos limitados por cota através da
`BuildingPipeline`.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
bash scripts/roh-world-restart.sh -c Debug
```

A suíte `ROH.Test.World` passou 83/83 em Debug antes e depois de reiniciar o
MongoDB.

### Consolidação do vertical slice em 24/12/2026

Matriz executada sobre o branch `ai/roh-009-worldbuilder` (commits `7cb350c3`..`654f74ef`):

```bash
export PATH="$HOME/.dotnet:$PATH"
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
dotnet test src/Launcher/Application.Tests/ROH.Launcher.Application.Tests.csproj -c Release
bash scripts/roh-unity-chunks.sh
```

Resultados observados:
- Backend + PostgreSQL/MongoDB descartáveis + reinício (Debug): `204/204` antes e depois do reinício (0 falhas, 0 ignorados).
- Backend + PostgreSQL/MongoDB descartáveis + reinício (Release): `204/204` antes e depois do reinício (0 falhas, 0 ignorados).
- Launcher (`ROH.Launcher.Application.Tests`, Release): `2/2`.
- Unity 6000.6.7f1 PlayMode isolado (`scripts/roh-unity-chunks.sh`): `4/4`.
- Unity 6000.6.7f1 batchmode compile de `src/Unity/ROH.WorldBuilder` (incluindo `Runtime/Core` e `WorldBuilderEditorBridge`): `0 erros CS`.

Bloqueadores externos restantes para a alpha jogável (exigem decisão/assets/execução humana):
- Catálogo artístico aprovado de prefabs/materiais e valores canônicos de lore/balanceamento.
- Ligação do cliente Unity à cena `MainWorld.unity` (ignorada pelo Git) e validação visual HDRP com dois clientes Unity simultâneos.
- Exposição de transporte WebSocket/gRPC dedicado para as novas APIs de `BuildingPipeline`, `GameplayEngine`, `TerrainSandbox` e `ArchitectExecutor`.
- Build reproduzível final do cliente Unity e roteiro de playtest humano.
- Avisos preexistentes `NU1902`/`NU1903` de dependências NuGet.

### Escala, coordenadas extensas e recuperação em 24/12/2026

`MongoBuildingStore.CreditResourcesOnceAsync` registra `operationId` em
`WalletDocument.AppliedOperations` com `AddToSet` condicional e retry limitado
para créditos idempotentes, inclusive após falha ou reinício (ROH-018). O
`MongoSettlementStore` passou a armazenar lease por tick (`ActiveTickNumber`,
`ActiveLeaseOwner`, `ActiveLeaseExpiresUtc`), com aquisição exclusiva,
expiração recuperável, liberação explícita e avanço CAS filtrado pelo owner e
pelo tick. O `LivingWorldSimulator` usa esse lease, retorna `LeaseBusy` quando
outro worker está ativo e repete o tick de forma segura após falha transitória:
créditos usam operation ID determinístico e reparos usam `MutationId`
determinístico por estrutura/tick, então um retry não duplica recursos nem
reparos e respeita a cota `MaxRepairsPerTick`.

`ScaleAndRecoveryTests` adiciona benchmarks smoke por região, lote de 64
construções, coordenadas distantes e mapeamento exato de chunks; os testes de
`CulturalArchitectsAndSimulationTests` cobrem retry após falha de avanço, lease
ocupado, expiração com fencing de owner e persistência Mongo antes/depois de
reinício.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug \
  --filter "FullyQualifiedName~ScaleAndRecoveryTests" \
  --logger "console;verbosity=detailed"
bash scripts/roh-world-restart.sh -c Debug --no-restore
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
```

Resultados observados:
- `ScaleAndRecoveryTests`: `3/3`. Benchmark local: região `4x4` (16 chunks)
  em `3,8 ms`; `12x12` (144 chunks) em `2,4 ms`; `20x20` (400 chunks) em
  `6,5 ms`; lote de 64 construções em `16,1 ms` (~`3976/s`). São smoke tests
  locais para detectar regressões grosseiras, não prova de capacidade de
  produção.
- `scripts/roh-world-restart.sh -c Debug --no-restore`: suíte `ROH.Test.World`
  `89/89` antes e `89/89` depois de reiniciar o MongoDB descartável.
- `scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug`: backend
  `210/210` antes e `210/210` depois de reiniciar MongoDB e PostgreSQL
  descartáveis.
- `scripts/roh-realtime-smoke.sh --restart --no-restore -c Release`: backend
  `210/210` antes e `210/210` depois do reinício.

Limites conhecidos: o lease cobre um tick lógico por assentamento, não uma
transação distribuída completa entre carteira, construções e estado do
assentamento; falhas entre efeitos e avanço são reparadas por idempotência e
retry limitado. Coordenadas extremas foram verificadas no núcleo determinístico
e no pipeline de construção; a cena Unity/HDRP e o transporte dedicado das
novas APIs continuam pendentes da validação de ROH-014.

### Asset Architect (ROH-019) em 24/12/2026

Auditoria prévia confirmou que `ROH.Service.World` já centraliza os domínios de
mundo/arquitetos e que `ROH.WorldBuilder` é o pacote procedural reutilizável;
não foi criado microsserviço novo. A extensão adiciona:

- Núcleo procedural puro em `ROH.WorldBuilder/Runtime/Core` (`ProceduralAssetModels`,
  `ProceduralGeometry`, `ProceduralAssetFactory`), determinístico por seed e
  dimensões para rochas/minerais, árvores/arbustos/raízes/plantas, vulcões/crateras,
  rios/lagos de lava, estradas/pontes, cavernas/túneis, paredes/pisos/telhados/
  torres/baluartes, casas e texturas PBR (`HDRP/Lit`, emissão, compressão BC7).
- `ROH.Service.World.AssetArchitect`: catálogo semântico normalizado e importador
  de manifesto Unity; resolvedor na ordem catálogo exato → alternativo →
  adaptação → composição modular → procedural → Blender (opcional) → provider
  externo autorizado → busca licenciada → placeholder pendente; fila persistente
  idempotente (`InMemoryAssetArchitectStore` e `MongoAssetArchitectStore`),
  recuperação de pedidos interrompidos após restart, validação automática com
  limites por categoria, orçamento de VRAM para RTX 3050 4 GB, checagens de
  normais/UVs/índices/colisores/LODs/HDRP/licenças/extensões perigosas/
  caminhos, preview SVG determinístico, perfis culturais configuráveis e
  auditoria. Nenhum asset é publicado automaticamente.
- Bridge tipada (`AssetArchitectBridgeExtensions.RegisterAssetArchitectTools`)
  com ferramentas de runtime `SearchAssets`, `InspectAsset`, `RequestAsset`,
  `ResolveAsset`, `PreviewAsset`, `GetAssetRequestStatus` e ferramentas
  developer-only de geração/validação/processamento/aprovação/rejeição/
  regeneração/publicação. Paths/argumentos livres e comandos são rejeitados;
  arquitetos territoriais só enxergam assets aprovados/publicados e os próprios
  pedidos.
- `AssetArchitectEditorBridge` (Unity batchmode): `asset.scan` importa prefabs/
  materiais existentes com metadados, hash e licença; packs de terceiros ficam
  `ThirdParty-Unverified`/`RedistributionAllowed=false` até evidência explícita.
  `asset.generateProcedural` cria PNGs, meshes, material HDRP e prefab com
  `LODGroup`/collider reais. `asset.buildBundles` gera AssetBundles comprimidos
  por plataforma e manifesto com SHA-256.
- `AssetBundleDistributionClient` (runtime Unity) baixa bundles sob demanda,
  verifica SHA-256 antes de usar, mantém cache por plataforma, ordena
  dependências e suporta rollback para bundle em cache. O catálogo/planner de
  distribuição no backend só inclui assets `Published`, redistribuíveis, com
  endereço `assets/...` seguro, ordenação topológica e rejeição de ciclos.
- Painel administrativo Blazor Server em
  `/Manager/AssetArchitect/AssetArchitectManager` (lista/filtra pedidos, inspeciona
  eventos, preview, relatório de validação/licença, versões e auditoria, processa,
  aprova, rejeita, pede regeneração e autoriza publicação). Usa Mongo quando
  `ROH_MONGO_WORLD_CONNECTION_STRING`/`ROH_MONGO_PLAYER_CONNECTION_STRING` está
  configurado e memória para desenvolvimento local.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --filter "FullyQualifiedName~AssetArchitectTests"
bash scripts/roh-world-restart.sh -c Release
dotnet test src/Test/ROH.Test/ROH.Test.csproj -c Release
dotnet test src/Launcher/Application.Tests/ROH.Launcher.Application.Tests.csproj -c Release
dotnet build src/Site/ROH.Site/ROH.Site/ROH.Site.csproj
bash scripts/roh-unity-asset-architect.sh
```

Resultados observados:
- `AssetArchitectTests`: `15/15` aprovados e `1` teste Mongo ignorado sem porta
  descartável. Cobrem todos os geradores, validadores negativos/limites/VRAM,
  catálogo e manifesto Unity (redistribuição terceira falsa), cadeia completa de
  fallback, composição/adaptação, cenário Demon Architect vulcânico ponta a ponta,
  idempotência/recuperação, rejeição/regeneração/publicação supervisionada,
  distribuição/cache/rollback/compatibilidade, bridge/permissões e providers
  externos desabilitados sem autorização.
- `scripts/roh-world-restart.sh -c Release`: `105/105` antes e `105/105` depois de
  reiniciar MongoDB descartável, incluindo persistência/recuperação Mongo do
  Asset Architect.
- Backend Release sem Mongo: `217/217` aprovados, `9` testes `[Mongo]`
  ignorados pelos atributos existentes; launcher Release `2/2`.
- `ROH.Site` compilou com `0` erros (9 avisos preexistentes de NuGet/Corona).
- `scripts/roh-unity-asset-architect.sh` (Unity 6000.6.7f1 batchmode isolado):
  compilou, gerou prefab/mesh/material/texturas reais para rocha e material de
  solo vulcânico, escaneou prefab existente mantendo licença terceira não
  redistribuível e construiu 2 AssetBundles Linux64 com hashes SHA-256
  verificados.

Limitações e bloqueadores registrados:
- Blender não está instalado neste ambiente (`command -v blender` vazio): o
  provider CLI, detecção e script allow-listed são opcionais e não foram
  executados de fato; a geração C# atende todo o fluxo offline.
- O pacote Unity Addressables não está no `manifest.json` do cliente; a
  distribuição incremental usa os módulos nativos AssetBundle/UnityWebRequest e
  endereços lógicos `assets/...`, permitindo migração futura para Addressables
  sem mudar IDs persistidos no servidor. Upload/CDN de produção e publicação
  automática não foram implementados por design.
- Providers externos de IA e busca licenciada permanecem interfaces opcionais,
  desabilitadas por padrão e sem serviços pagos; o teste cobre que não são
  chamados sem autorização.
- O painel admin foi validado por compilação na entrega inicial; a autorização
  administrativa foi reforçada em 25/12/2026 (seção abaixo), mas não houve
  teste visual em browser.
- HDRP/Lit real e validação visual com GPU não foram exercitados no projeto
  temporário isolado (usa fallback `Standard` se HDRP não estiver disponível);
  a geração em projeto Unity principal deve usar o shader HDRP já instalado.

### Transporte isolado de construção e gameplay (ROH-014) em 24/12/2026

O host de `RealtimeSmokeTests` conecta dois clientes .NET autenticados ao
`RealtimeConnectionManager`. O `Program.cs` do Gateway não registra o
`WorldActionHandler`. A ativação fora do teste aguarda confirmação de protocolo.
O host inicializa apenas personagens permitidos, mantém os dados existentes
e credita o saldo de desenvolvimento uma vez por personagem e mundo.

| Evento de entrada no teste | Conteúdo MessagePack | Resposta |
| --- | --- | --- |
| `World.BuildingPreview` | `BuildingCommand` com `Place` | `World.BuildingPreviewResult` |
| `World.BuildingExecute` | `BuildingCommand` com `Place` | `World.BuildingReceipt` |
| `World.CombatAttack` | `WorldAttackRequest` | `World.CombatResult` |
| `World.AcceptQuest`, `World.TurnInQuest` | `WorldQuestRequest` | `World.ActionStatus` |
| `World.EquipItem` | `WorldItemRequest` | `World.ActionStatus` |
| `World.CharacterState` | Array vazio | `World.CharacterStateResult` |

Os pedidos têm tamanho máximo de 1 KiB e quantidade fixa de campos. O
servidor rejeita bytes excedentes, limita a frequência por sessão e responde
com `World.ActionStatus` nos erros de formato ou autorização. Os contratos
locais para terreno e arquitetos permanecem sem rota. O consumo de itens
aguarda um identificador idempotente. A sessão fornece a identidade, o
mundo e a posição restaurada ou aceita pelo PlayerSync.

O teste verifica a recusa de construção pelo visitante, a prévia sem débito,
a casa persistida com um único débito, o alcance após movimento rejeitado,
a disputa pela mesma criatura, o equipamento, a entrega única de missão,
o replay de loot e a recuperação do personagem na reconexão e após reinício.
O relógio simulado avança após a disputa para separar o teste de alcance do
intervalo entre ataques.

A exclusão mútua vale para uma instância do handler. A seção sobre escritas
atômicas abaixo descreve a proteção adicional das ações no replica set. A réplica do lote é validada nos
clientes .NET e ainda precisa ser ligada à cena Unity. Nenhum cliente Unity ou playtest humano foi executado nesta etapa.

Comandos a partir da raiz com .NET 10 e Podman em 24/12/2026

```bash
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug --filter FullyQualifiedName~RealtimeSmokeTests
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
dotnet test src/Launcher/Application.Tests --no-restore -c Release
```

O teste focado passou 1/1 nas duas fases. A suíte completa passou 239/239 em
cada configuração antes e depois do reinício de PostgreSQL e MongoDB. O
launcher passou 2/2. Os logs locais estão em `/tmp/roh014-socket-2.log`,
`/tmp/roh014-debug.log`, `/tmp/roh014-release.log` e `/tmp/roh014-launcher.log`.
Persistem avisos NuGet NU1902 e NU1903 já presentes na compilação inicial.

#### Réplica compartilhada do lote de construção

No host isolado, o chunk `(0, -1)` é reservado para a construção com custo.
O cliente solicita `Smoke.Sync` e recebe páginas `Smoke.Page`. Uma leitura
consulta o armazenamento de construção sob a mesma exclusão mútua das
escritas. O servidor só publica revisões contíguas com IDs e prefabs válidos.
A rota `Smoke.Place` recusa o lote. O chunk `(0, 0)` continua no sandbox
original. Não há cópia dos objetos para outra coleção.

A projeção é limitada a colocações no plano Y zero, sem rotação, remoções,
reparos ou melhorias. Os clientes solicitam atualizações. Cada leitura valida
o conjunto completo de até 1.024 objetos antes de enviar as diferenças.
O teste compara os IDs da casa e do muro e alimenta o agendador do
`ChunkPrefabLoader` com instâncias em memória. As posições globais esperadas
são `(8, 0, -8)` e `(14, 0, -8)`. Após a reconexão e o reinício, os dois
recibos continuam válidos e o saldo inicial de 500 por recurso fica em
476 de madeira e 484 de pedra.

Repetindo os três comandos de `roh-realtime-smoke.sh` acima, o cenário
focado passou 1/1 nas duas fases. A suíte completa passou 240/240 em
Debug e Release antes e depois do reinício dos dois bancos, sem testes
ignorados. Logs locais em `/tmp/roh014-housing.log` e
`/tmp/roh014-housing-full.log`.

### Escritas atômicas no host isolado em 24/12/2026

O script de tempo real inicia um replica set MongoDB descartável de um nó,
espera a eleição do primário e usa a porta local do Podman. O script de
reinício de mundo continua usando MongoDB standalone.

O host de jogo habilita transações em `MongoBuildingStore`. A limitação de
frequência ocorre antes da transação. A leitura do recibo, a validação do
comando, o saldo, a revisão, a estrutura e a auditoria compartilham uma sessão
com leitura de snapshot e confirmação por maioria. O driver pode repetir a
operação em caso de conflito transitório. Se duas primeiras inserções
disputarem uma chave, uma nova tentativa lê o recibo ou a revisão do vencedor.
O prazo total é de dez segundos. Em caso de confirmação incerta, o cliente
deve repetir o mesmo identificador. O host não troca automaticamente para
escritas sem transação. O construtor original do repositório mantém o modo
standalone para os demais consumidores.

O teste `BuildingReceiptFailureRollsBackWalletRevisionAndStructure` configura
a coleção descartável para rejeitar um recibo específico. Depois da rejeição
MongoDB 121, os saldos permanecem em 50, a revisão em zero e o lote e a
auditoria vazios. Duas instâncias da pipeline executam a mesma colocação
válida. Uma cria a casa e a outra recupera seu recibo. Após o reinício há
uma casa, uma revisão, um recibo, 30 de madeira e 40 de pedra.

```bash
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug --filter 'FullyQualifiedName~AtomicWorldTests|FullyQualifiedName~RealtimeSmokeTests|FullyQualifiedName~BuildingPipelineTests'
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
bash scripts/roh-world-restart.sh --no-restore --no-build -c Release
```

Antes e depois do reinício passaram 5/5 no filtro Debug e 241/241 em Release.
No modo standalone passaram 106 em cada fase e o teste de transação foi
ignorado por exigir replica set. Logs locais em `/tmp/roh-atomic-building.log`
e `/tmp/roh-atomic-building-full.log`. Estes testes cobrem falhas durante uma
nova operação. Não reparam automaticamente inconsistências preexistentes.

#### Combate e recompensas

O host habilita o mesmo modo transacional no `GameplayEngine`. Cada ataque
lê o estado, altera a criatura e o personagem e grava o recibo na mesma
transação. Equipamento, uso de consumíveis, mudanças de missão e a rotina
de renascimento também usam sessões próprias quando executados nesse modo.
A lista de eventos acessíveis pelos sockets permanece igual.

O teste `CombatFailureRollsBackKillAndRewardsAndOnlyOneContenderCanWin`
provoca uma rejeição do recibo de combate pelo servidor MongoDB. A criatura
continua viva e o personagem preserva inventário, XP, progresso de missão,
revisão e horário do último ataque. Em seguida, duas instâncias do motor
disputam a mesma criatura com jogadores diferentes. Apenas o vencedor ganha
loot e pode concluir a missão. Duas entregas simultâneas geram uma única
recompensa. Após reiniciar os bancos, o teste lê o recibo, repete o ataque e
confere o estado persistido dos dois personagens e da criatura.

```bash
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug --filter 'FullyQualifiedName~AtomicWorldTests|FullyQualifiedName~RealtimeSmokeTests|FullyQualifiedName~GameplayLoopTests'
bash scripts/roh-realtime-smoke.sh --restart --no-restore --no-build -c Debug
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
bash scripts/roh-world-restart.sh --no-restore --no-build -c Release
dotnet test src/Launcher/Application.Tests --no-restore -c Release
```

O teste usa uma única instância MongoDB. Ele não simula perda do primário
durante o commit, transação entre PostgreSQL e MongoDB ou distribuição do
Gateway. Os dados iniciais do cenário continuam sendo preparados antes de
aceitar conexões. O Gateway normal permanece sem as rotas de jogo.

O filtro passou 6/6 nas duas fases. A suíte completa passou 242/242 em Debug
e Release antes e depois de reiniciar os bancos. No modo standalone passaram
106 e os dois testes específicos de replica set foram ignorados em cada fase.
Launcher Release 2/2. Logs em `/tmp/roh-atomic-combat.log` e
`/tmp/roh-atomic-combat-full.log`.

### Renascimento após reinício em 24/12/2026

A rotina periódica e o ataque usam a mesma regra de renascimento do servidor.
Se o prazo venceu durante uma interrupção, o primeiro ataque válido calcula
o dano sobre a vida restaurada. A gravação inclui as duas mudanças de revisão
e só ocorre se o ataque passar pelas validações. Cada ataque lê apenas a
criatura solicitada. O host isolado não agenda uma varredura periódica do
mundo nem envia notificações de renascimento.

O relógio de teste simula uma solicitação 1 ms antes do prazo após reiniciar
os bancos. O servidor recusa essa solicitação. No instante devido, a repetição
do ataque antigo retorna o recibo sem alterar a criatura. Um novo ataque
concede 50 XP uma vez. Dois clientes disputam o segundo alvo que renasce e
apenas um vence. O teste em memória também cobre golpe fora de alcance,
dano não letal, revisão e interação com a rotina periódica.

```bash
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug --filter 'FullyQualifiedName~GameplayLoopTests|FullyQualifiedName~RealtimeSmokeTests'
bash scripts/roh-realtime-smoke.sh --restart --no-restore --no-build -c Debug
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
```

Filtro Debug 5/5 e suíte completa 243/243 em Debug e Release, tanto antes
quanto depois do reinício. Logs locais em `/tmp/roh-respawn.log` e
`/tmp/roh-respawn-full.log`. A validação visual no Unity continua pendente.

### Sessão de chunks no Unity em 25/12/2026

Na branch `ai/roh-006-unity-chunk-session`, foi adicionado
`ChunkSessionBehaviour` (reutilizável, sem alterar `MainWorld.unity`) em
`src/Unity/ReignOfHumanae.Unity/Assets/_ROH/World/ChunkSessionBehaviour.cs`
(incluído na allow-list do `.gitignore`), ligando `WebSocketService`,
`ChunkRealtimeSocket<GameObject>`, `ChunkRealtimeClient<GameObject>`,
`ChunkStreamer<GameObject>` e `UnityChunkPrefabs` com rastreamento de alvo por
fronteira de chunk, polling periódico não destrutivo (usando
`ChunkClientSession.HasPendingRequestFor`) e descarte seguro em `OnDestroy()`.

`src/Unity/Tests/ChunkPrefabPlayModeTests.cs` ganhou
`TwoClientsConvergeOnNegativeChunkHouseAndWallAndRecoverOnReconnect`, validando
dois clientes independentes no chunk negativo `(0, -1)` com casa/muro em
`(8, 0, -8)` e `(14, 0, -8)`, snapshot inicial, delta incremental, colisores
físicos, reconexão do cliente B e descarga completa ao sair da área.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug --filter "FullyQualifiedName~ChunkRealtimeClientTests" -v minimal
bash scripts/roh-unity-chunks.sh
~/Unity/Hub/Editor/6000.6.7f1/Editor/Unity -batchmode -nographics -quit -projectPath "$PWD/src/Unity/ReignOfHumanae.Unity" -logFile /tmp/roh-main-compile.log
```

Resultados:
- `ChunkRealtimeClientTests`: `6/6` (e suíte `Chunk` não-Mongo anterior `47/47`, 4 ignorados sem porta descartável).
- PlayMode Unity 6000.6.7f1 isolado: `5/5`.
- Compilação batchmode do projeto Unity principal: `0 erros CS` (`/tmp/roh-main-compile.BBMo0W.log`); `Assembly-CSharp.csproj` regenerado foi restaurado e não entrou no commit.

Pendências mantidas: catálogo artístico aprovado, ativação explícita do
protocolo `World.*` fora do host de teste, ligação na cena `MainWorld.unity` e
playtest humano.

### Adaptador Unity para patches de terreno em 25/12/2026

Na branch `ai/roh-008-unity-terrain-patches`, foi adicionado
`src/Unity/ROH.WorldBuilder/Runtime/UnityTerrainPatchApplier.cs`, contendo:
- `TerrainStateBlob`: decodificador binário little-endian compatível com
  `ROH.StandardModels.World.TerrainStateCodec` (magic `0x54484F52`, versão 1,
  cabeçalho de 32 bytes, teto de 12 MiB, verificação SHA-256, faixa `[0,1]`
  para alturas e valores binários para holes).
- `UnityTerrainPatchApplier`: captura/restaura `TerrainBaselineSnapshot` para
  rollback exato, valida todas as resoluções e camadas antes de mutar
  `TerrainData`, normaliza alphamaps, converte a semântica de holes
  (`1 -> false`, `0 -> true` no Unity) e aplica camadas de detalhes.

Validação executada:

```bash
bash scripts/roh-unity-terrain.sh
```

Resultado: `Terrain PlayMode passed 2/2` no Unity 6000.6.7f1 (aplicação de
alturas/paint/holes/details com `Terrain.SampleHeight`, rollback para baseline
e rejeição de hash adulterado, magic inválido, byte extra, hole não binário e
incompatibilidade de resolução sem mutar o terreno). Permanecem fora do escopo o
transporte de rede para patches de terreno e a validação visual HDRP.

### Validador local de ghost preview em 25/12/2026

Na branch `ai/roh-007-unity-preview`, foi adicionado
`src/Unity/ReignOfHumanae.Unity/Assets/_ROH/World/BuildingPreviewValidator.cs`
(incluído na allow-list do `.gitignore` e vinculado ao `ROH.Test.csproj`). Ele
espelha apenas para feedback visual (não confiável) as checagens de entrada,
limites do chunk, distância, inclinação, sobreposição contra `ChunkPiece`s e
recursos exibidos. A `BuildingPipeline` do servidor continua sendo a única
autoridade.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Release --filter "FullyQualifiedName~BuildingPreviewValidatorTests|FullyQualifiedName~ChunkRealtimeClientTests" -v minimal
```

Resultado: `7/7` aprovados em Release sem avisos CS nos arquivos novos.

### Autorização administrativa e persistência do Asset Architect em 25/12/2026

Na branch `ai/roh-compose-build`, o painel do Asset Architect passou a validar
quem administra no servidor e o serviço Blazor do Compose passou a usar o
MongoDB configurado:

- `ROH.Service.Authentication.JwtTokenValidator` valida o token emitido pelo
  `AuthService` no servidor (assinatura HMAC SHA-256, issuer, audience,
  expiração com `ClockSkew = Zero`) e exige `jti` com GUID de conta não vazio.
- `ROH.Service.World.AssetArchitect.AssetArchitectAdminPolicy` lê a allowlist
  `ROH_ASSET_ARCHITECT_ADMIN_IDS` (GUIDs separados por vírgula, ponto e vírgula
  ou espaços). Configuração ausente, vazia ou inválida nega todos os acessos
  (fail closed).
- `ROH.Site.Api.AssetArchitectAdminAccess` combina a validação do JWT com a
  allowlist; `AssetArchitectAdminService` exige autorização em toda leitura e
  mutação e deriva o `reviewerId` do `jti` validado, removendo a identidade
  enviada pelo cliente. A tela mostra acesso negado quando o token é inválido,
  expirado ou de conta fora da allowlist.
- `AssetArchitectAdminRuntime` concentra a inicialização única do catálogo e a
  recuperação de pedidos interrompidos, usando Mongo quando
  `ROH_MONGO_WORLD_CONNECTION_STRING`/`ROH_MONGO_WORLD_DATABASE` existem e
  memória apenas como fallback local.
- `compose.yml` passou a definir no `blazor` a conexão/database do Mongo, a
  dependência de saúde do `mongodb` e o repasse de
  `ROH_ASSET_ARCHITECT_ADMIN_IDS` (vazio por padrão, negando acesso até ser
  configurado). O `Dockerfile` do Site foi atualizado com os projetos de
  restore necessários.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug --filter "FullyQualifiedName~JwtTokenValidatorTests|FullyQualifiedName~AssetArchitectAdminPolicyTests" -v minimal
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug -v minimal
dotnet build src/Site/ROH.Site/ROH.Site/ROH.Site.csproj -c Release --no-restore
podman compose -f compose.yml build blazor
```

Resultados observados:
- Filtro de autenticação/política: `7/7` aprovados.
- Suíte backend Debug: `241` aprovados, `11` ignorados (testes `[Mongo]` e
  integrações dependentes de banco descartável), `0` falhas de `252`.
- Build Release do `ROH.Site`: `0` erros; imagem `roh_blazor` construída pelo
  `podman compose` com exit `0`.

Limitações registradas: não houve teste de navegador nem execução do container
Blazor contra Mongo; a persistência/admin do painel foi verificada por
compilação, testes de política/JWT e build da imagem. O fallback local da chave
`ROH_KEY_TOKEN` continua o mesmo dos demais serviços de desenvolvimento; em
produção é necessário configurar uma chave forte e a allowlist de admins. O
fluxo de assets mantém aprovação e publicação humanas explícitas, sem
auto-publicação.

### Processamento em lote de pedidos pendentes do Asset Architect em 25/12/2026

Na branch `ai/roh-compose-build`, o painel ganhou uma ação explícita para
processar pedidos pendentes em lote limitado, sem aprovar nem publicar:

- `AssetArchitectSystem.ProcessPendingRequestsAsync(maxRequests)` aceita de `1`
  a `20` pedidos, chama `ProcessNextPendingAsync` em sequência e retorna os
  pedidos processados. Cada pedido continua indo para `AwaitingReview` com
  `RequiresHumanApproval = true` e relatório de validação; nenhum ativo é
  aprovado, publicado ou exposto ao catálogo de runtime antes da revisão
  humana.
- `AssetArchitectAdminService.ProcessPendingRequestsAsync` exige a mesma
  autorização administrativa server-side (JWT + allowlist) antes de processar
  no máximo 10 pedidos por clique.
- A tela `/Manager/AssetArchitect/AssetArchitectManager` ganhou o botão
  `Process pending`, desabilitado durante carregamento/operação, que atualiza a
  lista, o detalhe selecionado e informa a quantidade processada.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug --filter "FullyQualifiedName~AssetArchitectTests" -v minimal
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug -v minimal
dotnet build src/Site/ROH.Site/ROH.Site/ROH.Site.csproj -c Release --no-restore
podman compose -f compose.yml build blazor
```

Resultados observados:
- `AssetArchitectTests`: `16` aprovados e `1` teste Mongo ignorado (`17` total),
  incluindo o novo teste de lote que confirma limite, idempotência,
  `AwaitingReview`, validação aprovada e ausência de publicação automática.
- Suíte backend Debug: `242` aprovados, `11` ignorados, `0` falhas de `253`.
- Build Release do `ROH.Site`: `0` erros; imagem `roh_blazor` reconstruída com
  exit `0`.

Limitações: o botão não foi exercitado em navegador nem contra Mongo real em
container; não há processamento automático em background, apenas disparo
explícito de administrador. Aprovação e publicação continuam manuais.

### Cobertura admin, token compartilhado e verificação em navegador em 25/12/2026

Na branch `ai/roh-019-admin-verification`, a autorização administrativa do
Asset Architect ganhou testes dedicados e o Compose passou a encaminhar
`ROH_KEY_TOKEN` de forma consistente:

- `src/Test/ROH.Test/World/AssetArchitectAdminServiceTests.cs` referencia
  `ROH.Site` e cobre `AssetArchitectAdminService`/`AssetArchitectAdminRuntime`:
  tokens vazios, inválidos, com chave errada, expirados, com issuer errado e de
  conta fora da allowlist são negados em todas as operações administrativas sem
  mutar pedido nem auditar; allowlist vazia falha fechada; token admin válido
  autoriza o lote limitado, mantém `AwaitingReview` com aprovação humana e
  deriva o `reviewerId` do `jti` validado para aprovação/publicação; o runtime
  inicializa uma vez mesmo sob concorrência, recupera pedidos interrompidos
  após falha transitória e persiste revisão/publicação em Mongo através de
  reinício.
- `compose.yml` passa `ROH_KEY_TOKEN` (com o fallback de desenvolvimento já
  usado pelo código) para todos os serviços que o consomem: `gateway`,
  `blazor`, `api-versionfiles` e `api-login`. `podman compose -f compose.yml
  config` confirmou o repasse com valores explícitos de ambiente.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug -v minimal
bash scripts/roh-world-restart.sh -c Debug --no-restore
dotnet build src/Site/ROH.Site/ROH.Site/ROH.Site.csproj -c Release --no-restore
ROH_KEY_TOKEN=test-key-123 ROH_ASSET_ARCHITECT_ADMIN_IDS=11111111-1111-1111-1111-111111111111 podman compose -f compose.yml config
```

Resultados observados:
- Suíte backend Debug: `245` aprovados, `12` ignorados, `0` falhas de `257`
  (inclui os novos testes de serviço/runtime).
- `roh-world-restart.sh` (Mongo descartável em loopback, antes e depois de
  reiniciar o Mongo): suíte `ROH.Test.World` com `117` aprovados e `2`
  ignorados em cada execução, incluindo o teste Mongo de
  `AssetArchitectAdminServiceTests`.
- Build Release do `ROH.Site`: `0` erros.
- `compose.yml config`: `ROH_KEY_TOKEN` presente em `gateway`, `blazor`,
  `api-versionfiles` e `api-login`; allowlist apenas em `blazor`.

Verificação manual em navegador: com a imagem `roh_blazor:latest` já construída
desta branch, um container Blazor e um MongoDB descartável em loopback, Firefox
162 headless via Marionette abriu
`/Manager/AssetArchitect/AssetArchitectManager` com JWT de conta na allowlist:
o painel carregou e o botão `PROCESS PENDING` respondeu
`Processed 0 pending request(s).`. Com JWT válido de conta fora da allowlist, a
página exibiu `ACCESS DENIED`/`You are not authorized to view this page.`.

Limitações: o teste de navegador exercitou o painel sem pedidos pendentes e não
repetiu o clique de revisão contra Mongo real a partir do browser; esse fluxo
foi coberto pelo teste Mongo de serviço. A imagem não foi reconstruída após a
mudança apenas de ambiente no `compose.yml`. O fallback de desenvolvimento de
`ROH_KEY_TOKEN` continua presente; produção exige chave forte e allowlist
configurada. Nenhum processamento em background, autoaprovação ou
autopublicação foi adicionado.

### Idempotência da fila do Asset Architect sob reprocessamento e lotes concorrentes em 25/12/2026

Na branch `ai/roh-019-admin-verification`, a fila de pedidos do Asset Architect
foi endurecida contra reprocessamento acidental e lotes concorrentes:

- `AssetArchitectSystem.ProcessRequestAsync` devolve o pedido inalterado quando
  ele já está em `AwaitingReview`, sem nova tentativa, novo relatório ou novo
  evento de auditoria; regeneração continua sendo uma ação explícita via
  `RequestRegenerationAsync`, que cria um novo pedido pendente.
- `AssetArchitectSystem.ProcessPendingRequestsAsync` serializa lotes com um
  semáforo próprio (`_pendingBatchGate`), mantendo `_processGate` por pedido.
  Lotes concorrentes não escolhem o mesmo pedido pendente nem deixam outro
  pedido para trás; cada pedido processado continua indo para `AwaitingReview`
  com aprovação humana obrigatória.
- `AssetArchitectTests` cobre o reprocessamento idempotente e dois lotes
  concorrentes de tamanho 1, usando um store de teste que bloqueia a primeira
  listagem de pendentes para forçar a disputa.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug --filter "FullyQualifiedName~AssetArchitectTests|FullyQualifiedName~AssetArchitectAdminServiceTests" -v minimal
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug -v minimal
bash scripts/roh-world-restart.sh -c Debug --no-restore
dotnet build src/Site/ROH.Site/ROH.Site/ROH.Site.csproj -c Release --no-restore
```

Resultados observados:
- Filtro Asset Architect/admin: `21` aprovados, `2` testes Mongo ignorados de
  `23`.
- Suíte backend Debug: `247` aprovados, `12` ignorados, `0` falhas de `259`.
- `roh-world-restart.sh` em Debug: suíte `ROH.Test.World` com `119` aprovados
  e `2` ignorados antes e depois de reiniciar o MongoDB descartável.
- Build Release do `ROH.Site`: `0` erros (4 avisos preexistentes de NuGet).

Limitações: a serialização de lotes é por processo (`AssetArchitectSystem`);
não foi adicionada coordenação distribuída entre múltiplas instâncias do
servidor. O painel e o fluxo de aprovação/publicação não mudaram e continuam
sem execução automática.

### Consistência da validação JWT em 26/12/2026

Na branch `ai/roh-019-admin-verification`, a validação de token foi alinhada
entre emissor e consumidores:

- `AuthService` e `JwtTokenValidator` usam os bytes ASCII de `ROH_KEY_TOKEN`;
  `ROH.Gateway`, `ROH.Api.VersionFiles` e `ROH.Site` usavam UTF-8 no
  `JwtBearer`, o que divergia para chaves fora de ASCII. Os três validadores
  agora usam ASCII, como o emissor documentado (chave de 32 caracteres ASCII).
- `ROH.Gateway`, `ROH.Gateway.RealtimeIdentityService`,
  `ROH.Api.VersionFiles` e `ROH.Site` passaram a restringir
  `ValidAlgorithms` a `HS256`, igual ao `JwtTokenValidator`; tokens com outro
  algoritmo, como `HS384`, são rejeitados.
- `JwtTokenValidatorTests` ganhou
  `RejectsUnsupportedAlgorithmAndMissingExpiration`, cobrindo algoritmo não
  suportado e token sem `exp`.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug --filter "FullyQualifiedName~JwtTokenValidatorTests|FullyQualifiedName~AuthServiceTest|FullyQualifiedName~AssetArchitectAdminPolicyTests" -v minimal
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug -v minimal
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug
dotnet build src/Gateway/ROH.Gateway/ROH.Gateway.csproj -c Release --no-restore
dotnet build src/Api/ROH.Api.VersionFiles/ROH.Api.VersionFiles.csproj -c Release --no-restore
dotnet build src/Site/ROH.Site/ROH.Site/ROH.Site.csproj -c Release --no-restore
```

Resultados observados:
- Filtro autenticação/política: `9` aprovados, `0` falhas.
- Backend Debug sem bancos: `248` aprovados, `12` ignorados, `0` falhas de
  `260`.
- `roh-realtime-smoke.sh --restart` em Debug com PostgreSQL/MongoDB
  descartáveis: `260/260` aprovados antes e depois de reiniciar os bancos,
  incluindo login/JWT, dois clientes, ações de mundo e persistência.
- Builds Release de `ROH.Gateway`, `ROH.Api.VersionFiles` e `ROH.Site`: `0`
  erros cada.

Limitações: o smoke usa a chave de desenvolvimento padrão (ASCII); a
consistência para chaves não-ASCII foi verificada por inspeção do código e
pelos testes do emissor/validador, não por um token real emitido pelo Gateway
com chave alternativa. Produção continua exigindo chave forte e allowlist
configurada; nenhuma credencial real foi usada.

### Guardas de revisão e idempotência de publicação do Asset Architect em 26/12/2026

Na branch `ai/roh-019-admin-verification`, as mutações de revisão do
`AssetArchitectSystem` passaram a compartilhar o mesmo semáforo por processo
(`_mutationGate`, antes `_processGate`) e ganharam guardas de estado:

- `ProcessRequestAsync` mantém a idempotência em `AwaitingReview` e em estados
  terminais; `ApproveRequestAsync` só aceita pedidos `AwaitingReview`
  (continua idempotente para pedidos já `Approved`/`Published`). Pedido
  `Pending` ou `Rejected` não pode ser aprovado por engano.
- `RejectRequestAsync` é idempotente em pedidos `Rejected` e recusa pedidos ou
  assets já `Published`, sem rebaixar o estado do asset publicado.
- `AuthorizePublicationAsync` serializa com as demais mutações; quando o asset
  já está `Published`, devolve o descritor sem alterar `UpdatedUtc` e sem
  duplicar o registro de auditoria `asset.published`.
- `AdminReviewTransitionsAreGuardedAndPublicationIsIdempotent` cobre aprovação
  prematura, pedido rejeitado, aprovação e publicação idempotentes, rejeição de
  pedido publicado e tentativa de rejeitar pedido `Approved` que referencia
  asset já publicado.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug --filter "FullyQualifiedName~AssetArchitectTests|FullyQualifiedName~AssetArchitectAdminServiceTests" -v minimal
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug -v minimal
bash scripts/roh-world-restart.sh -c Debug --no-restore
dotnet build src/Site/ROH.Site/ROH.Site/ROH.Site.csproj --no-restore -c Release -v minimal
```

Resultados observados:
- Filtro Asset Architect/admin: `22` aprovados, `2` testes Mongo ignorados de
  `24`.
- Suíte backend Debug sem bancos: `249` aprovados, `12` ignorados, `0` falhas
  de `261`.
- `roh-world-restart.sh` em Debug: `120` aprovados e `2` ignorados de `122`
  antes e depois de reiniciar o MongoDB descartável, incluindo persistência
  admin/reviewer e fila no Mongo.
- Build Release do `ROH.Site`: `0` erros (4 avisos preexistentes de NuGet).

Limitações: o semáforo de mutações é por instância/processo; não há CAS ou
transação no MongoDB coordenando múltiplas instâncias do serviço. A aprovação e
a publicação continuam exclusivamente manuais por administrador autorizado,
sem execução automática.

### Idempotência de submissões concorrentes do Asset Architect em 26/12/2026

Na mesma branch, `SubmitRequestAsync` passou a serializar por processo a
consulta da chave de idempotência, a criação, a gravação do pedido e a
auditoria usando `_submitGate`. Duas chamadas concorrentes com a mesma chave
agora retornam o mesmo pedido e produzem um único registro
`request.created`, em vez de auditorias duplicadas.

- `RequestRegenerationAsync` mantém `_mutationGate` e chama
  `SubmitRequestAsync` (`_submitGate`); nenhum fluxo adquire `_mutationGate`
  dentro de `_submitGate`, sem ciclo de locks.
- `ConcurrentDuplicateSubmissions_ConvergeToSingleRequestAndAudit` usa um
  store que bloqueia a primeira consulta de idempotência e mede a concorrência
  máxima de consultas, confirmando serialização e registro único de auditoria.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug --filter "FullyQualifiedName~AssetArchitectTests|FullyQualifiedName~AssetArchitectAdminServiceTests" -v minimal
dotnet test src/Test/ROH.Test/ROH.Test.csproj --no-restore -c Debug -v minimal
bash scripts/roh-world-restart.sh -c Debug --no-restore
dotnet build src/Site/ROH.Site/ROH.Site/ROH.Site.csproj --no-restore -c Release -v minimal
```

Resultados observados:
- Filtro Asset Architect/admin: `23` aprovados, `2` testes Mongo ignorados de
  `25`.
- Suíte backend Debug sem bancos: `250` aprovados, `12` ignorados, `0` falhas
  de `262`.
- `roh-world-restart.sh` em Debug: `121` aprovados e `2` ignorados de `123`
  antes e depois de reiniciar o MongoDB descartável.
- Build Release do `ROH.Site`: `0` erros (4 avisos preexistentes de NuGet).

Limitações: a serialização de submissões é por processo; múltiplas instâncias
do serviço ainda não têm coordenação distribuída/CAS no MongoDB, dependendo do
ID determinístico do pedido e do upsert para convergência.

### Escopo de idempotência por solicitante e propriedade na regeneração em 26/12/2026

Na branch `ai/roh-019-queue-consistency`, a fila passou a separar pedidos por
solicitante. Dois arquitetos podem enviar a mesma chave pelo bridge
`RequestAsset` sem receber os dados um do outro.

O MongoDB consulta o índice de `_id` pelo identificador determinístico original.
A leitura confere a identidade e a chave no JSON, inclusive em documentos antigos
sem o campo externo `RequesterId`. A busca independe do tamanho de uma página.
O teste de reinício remove esse campo em um banco descartável e confere que o
reenvio pelo dono recupera o mesmo pedido com uma única entrada de criação.

A regeneração mantém o solicitante original, registra o revisor na auditoria e
usa uma nova chave curta mesmo quando a chave anterior já ocupava 128 caracteres.

```bash
dotnet test src/Test/ROH.Test --no-restore -c Debug --filter FullyQualifiedName~AssetArchitect
bash scripts/roh-world-restart.sh --no-restore -c Debug --no-build
```

O filtro passou em 29 testes e ignorou 3 sem MongoDB. A suíte World passou
em 125 testes antes e depois do reinício. Dois testes exigem um replica set
e foram ignorados nas duas execuções. A revisão e publicação continuam manuais.

### Criação concorrente em duas instâncias do Asset Architect em 26/12/2026

A leitura anterior à criação podia ficar desatualizada. Se outra instância
processasse o mesmo pedido nesse intervalo, uma substituição com upsert
voltaria a fila para `Pending`. Agora a criação usa `TryAdd` sob lock em memória
e `InsertOneAsync` com o índice único de `_id` no MongoDB. Em caso de duplicata,
o serviço relê e verifica o pedido existente. Apenas a instância que inseriu
o documento registra `request.created`.

Os testes pausam a primeira instância logo após uma consulta sem resultado.
Outra instância insere o pedido e o processa até `AwaitingReview`. Ao retomar,
a primeira recebe o estado atualizado. Os testes verificam o estado persistido,
as tentativas e a existência de uma única entrada de criação na auditoria.

```bash
dotnet test src/Test/ROH.Test --no-restore -c Debug --filter FullyQualifiedName~AssetArchitect
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
```

O filtro em Debug passou em 30 testes e ignorou 4 sem MongoDB.
Na primeira fase em Release, 267 de 268 testes passaram, incluindo a disputa
no MongoDB. O teste de dois clientes excedeu o tempo de 20 segundos na conexão
ao PostgreSQL durante as migrações, enquanto o Compose compilava as imagens.
A execução parou antes do reinício dos bancos.

A criação do pedido e a auditoria ainda usam gravações separadas. Uma falha
entre essas operações pode deixar o registro de auditoria ausente. Processamento
e revisão continuam com bloqueios por instância.

### Publicação por versão e recuperação paginada em 26/12/2026

A autorização explícita de publicação agora exige uma versão e só alcança
pedidos aprovados com o mesmo ID de asset e a mesma versão. O serviço percorre
os pedidos aprovados em páginas de até 100 registros, ordenadas pelo ID do
pedido. A recuperação após reinício usa a mesma leitura para pedidos em
`Resolving`. O cursor avança pelo último ID lido, mesmo quando a atualização
remove um registro do filtro.

As duas operações conferem o estado esperado no momento da gravação. Assim,
uma alteração de estado entre leitura e escrita impede a substituição daquele
registro. A verificação não distingue duas edições que mantêm o mesmo estado.
O filtro de publicação por asset e versão ocorre em memória por página para
manter compatibilidade com os documentos antigos. A ordenação por prioridade
na lista do painel e o limite do processamento por clique permanecem iguais.

Os testes cobrem 101 pedidos interrompidos, múltiplas páginas de aprovações
(501 pedidos adicionais em memória e 101 no MongoDB), uma versão distinta e
uma gravação atrasada após publicação.

```bash
export DOTNET_PROCESSOR_COUNT=4
dotnet test src/Test/ROH.Test --no-restore -c Release --filter FullyQualifiedName~AssetArchitect
bash scripts/roh-realtime-smoke.sh --restart --no-restore --no-build -c Release
```

O filtro em Release passou em 31 testes e ignorou 5 que exigem MongoDB.
O smoke passou em 269 de 270 na primeira fase, incluindo os testes da fila
no MongoDB. A migração do PostgreSQL no teste de dois clientes excedeu o prazo
durante o build paralelo do Compose. O script parou antes do reinício.

### Revisão vinculada ao relatório e à versão em 26/12/2026

Quando um pedido identifica um asset sem indicar a versão, a aprovação e a
rejeição são recusadas. A aprovação exige que o relatório aprovado corresponda
ao ID e à versão do candidato. Uma revisão atrasada também não pode reverter
um asset já publicado para `Approved`. Os testes simulam dados inconsistentes
e uma segunda solicitação de revisão para o mesmo asset.

```bash
DOTNET_PROCESSOR_COUNT=4 dotnet test src/Test/ROH.Test --no-restore -c Release --filter FullyQualifiedName~AssetArchitect
```

O filtro Release passou em 32 testes e ignorou 5 sem conexão ao MongoDB.

### Validação isolada do backend em 26/12/2026

Com o código de `007ba277` já compilado em Release, o comando abaixo passou em
271 de 271 testes antes e depois do reinício do PostgreSQL e do MongoDB
descartáveis. O teste de dois clientes manteve o prazo original. Os dois
timeouts das execuções anteriores não se repetiram com o Compose parado.

```bash
DOTNET_PROCESSOR_COUNT=4 bash scripts/roh-realtime-smoke.sh --restart --no-restore --no-build -c Release
```

### Repetição e reversão de planos territoriais em 26/12/2026

O executor verifica o identificador derivado do plano, da semente e do índice
da etapa, seguindo os dois planejadores existentes. Para repetir um comando,
ele recupera a revisão esperada original a partir da revisão gravada no recibo.
A mesma verificação da `BuildingPipeline` confere o ator, o papel e o conteúdo
do comando. Mudanças de posição, chunk, rotação, prefab ou modo de execução
são recusadas sem atribuir aquela estrutura ao plano.

A lista de reversão é local ao executor e separada por arquiteto e plano.
Cada etapa concluída entra na lista. Uma remoção que atingiu o limite de
comandos pode ser tentada de novo. Reiniciar o executor exige repetir o plano
original para recuperar os IDs pelos recibos duráveis. O teste MongoDB usa
duas casas no mesmo chunk, confere que o custo foi cobrado uma vez, recusa
um plano deslocado e verifica a reversão após o reinício.

O Gateway comum permanece sem agendamento de arquitetos ou novos eventos.

```bash
export DOTNET_PROCESSOR_COUNT=4
dotnet test src/Test/ROH.Test --no-restore -c Release --filter 'FullyQualifiedName~DemonArchitectTests|FullyQualifiedName~BuildingPipelineTests|FullyQualifiedName~CulturalArchitectsAndSimulationTests|FullyQualifiedName~LlmArchitectPlannerTests'
```

O filtro passou em 15 testes e ignorou o caso MongoDB sem banco. Em 27/12,
a execução completa com bancos descartáveis passou em 274 testes antes e
depois do reinício. O cenário MongoDB confirmou o replay das revisões
originais e a reversão das duas casas.

### Prazos do teste de dois clientes em 27/12/2026

O teste esgotou o prazo compartilhado na migração do PostgreSQL e, em outra
execução, na movimentação. Agora há até 60 segundos para preparar as bases,
autenticar os jogadores e iniciar os servidores. A sessão WebSocket mantém
20 segundos a partir da inicialização do host. A mudança afeta somente o teste.

```bash
export DOTNET_PROCESSOR_COUNT=4
dotnet build src/Test/ROH.Test --no-restore --no-dependencies -c Release
bash scripts/roh-realtime-smoke.sh --restart --no-restore --no-build -c Release
```

Com as dependências já compiladas em Release, o build terminou sem erros e
com avisos NU1902/NU1903. A suíte passou em 274 de 274 testes nas duas fases
(34 e 32 segundos para a suíte inteira), sem testes ignorados.

### Reversão direta de planos persistidos em 27/12/2026

O executor grava o identificador do plano e o índice da etapa com cada
estrutura nova. Somente a chamada interna do servidor informa esses campos.
A gravação usa a mesma sessão da construção quando há transações habilitadas.
O contrato de rede de construção permanece igual.

A reversão explícita consulta estruturas ativas no mesmo mundo e versão
base, para o arquiteto e plano indicados. O servidor confere o proprietário
e remove as estruturas pela `BuildingPipeline` em ordem inversa das etapas.
Cada chamada seleciona até 16 estruturas e continua sujeita ao limite de
comandos disponível. Se ainda houver pendências, outra chamada pode continuar
após reinício. Estruturas antigas sem o vínculo exigem replay exato no
executor que fará a reversão.

A consulta é limitada por chamada e não adiciona um índice MongoDB. Antes
de usar a operação em regiões grandes, medir a consulta na coleção de
estruturas com volume representativo.

```bash
export DOTNET_PROCESSOR_COUNT=4
dotnet test src/Test/ROH.Test --no-restore -c Release --filter 'FullyQualifiedName~DemonArchitectTests|FullyQualifiedName~BuildingPipelineTests|FullyQualifiedName~CulturalArchitectsAndSimulationTests|FullyQualifiedName~LlmArchitectPlannerTests'
bash scripts/roh-realtime-smoke.sh --restart --no-restore --no-build -c Release
```

O filtro passou em 16 testes com um caso MongoDB ignorado sem banco. O smoke
passou em 275 de 275 testes antes e depois do reinício. Um novo executor
removeu as duas casas sem receber o plano original. A segunda tentativa
não removeu nenhum objeto. Também houve cobertura para planos do mesmo
arquiteto no mesmo chunk, pedidos de outro proprietário, versões base
distintas, documentos antigos em memória e retomada após limite de comandos.

### Reembolso de construções administrativas em 27/12/2026

O modo de desenvolvimento cria estruturas como administrador, sem debitar
materiais. A reversão usa um ator NPC para respeitar as permissões de terreno.
Antes da correção, esse ator recebia um reembolso por uma construção gratuita.
O teste `DevelopmentRollbackCannotMintResourcesAndLiveRollbackRefundsOnlyOnce`
registrou 1.010 unidades de madeira após a reversão, para um saldo inicial
de 1.000.

A `BuildingPipeline` passou a verificar o papel do proprietário gravado na
estrutura antes de calcular o reembolso. A casa criada pelo administrador
mantém os saldos iniciais de madeira e pedra. No modo de mundo vivo, a casa
custa 20 de madeira e 10 de pedra e devolve 10 e 5 na primeira remoção.
Uma segunda tentativa não concede recursos.

```bash
export DOTNET_PROCESSOR_COUNT=4
dotnet build src/Service/ROH.Service.World --no-restore --no-dependencies -c Release
dotnet test src/Test/ROH.Test --no-restore -p:BuildProjectReferences=false -c Release --filter 'FullyQualifiedName~DemonArchitectTests|FullyQualifiedName~BuildingPipelineTests'
bash scripts/roh-realtime-smoke.sh --restart --no-restore --no-build -c Release
```

O serviço World compilou sem avisos ou erros. O projeto de testes emitiu
avisos NU1902/NU1903. O filtro passou em 9 testes e ignorou 1 sem MongoDB.
O smoke executou os 276 testes em Release nas duas fases com zero falhas
e zero ignorados, incluindo o cenário de dois clientes e a repetição após
reinício do PostgreSQL e do MongoDB.

## ROH-014 / ROH-016 — Painel de gerenciamento de mundo (2026-12-27)

O Site oferece `/Manager/World/WorldManager` em português e inglês. O menu e
o serviço verificam o JWT e a lista independente de contas em
`ROH_WORLD_ADMIN_IDS`. A lista vazia e a chave pública de desenvolvimento
impedem o acesso. A configuração está em [README.md](../README.md#world-administration).

A visão cobre até 100 pares de mundo e versão base com dados em
`world_chunks`, `world_terrain`, `world_claims`, `world_structures` ou
`world_settlements`. As contagens são consultas independentes. O botão
Atualizar recarrega o inventário. A listagem traz dez assentamentos por
página e os dez últimos registros de construção do mundo selecionado.

A pausa em `92d0c31a` impede novas reservas de ciclo. Um ciclo já reservado
pode terminar. Uma confirmação concorrente com revisão antiga falha e
recarrega o estado. O documento guarda apenas a última alteração de controle
com conta, horário UTC e revisão. Retomar permite que o próximo ciclo seja
executado quando um host o solicitar. O painel não cria assentamentos,
agenda arquitetos nem interrompe sessões de jogadores.

### Verificação local

```bash
bash scripts/roh-world-restart.sh --no-restore -c Release
dotnet test src/Test/ROH.Test --no-restore -c Release --filter 'FullyQualifiedName~WorldAdmin|FullyQualifiedName~AssetArchitectAdmin'
dotnet publish src/Site/ROH.Site/ROH.Site/ROH.Site.csproj --no-restore -c Release -o /tmp/roh-world-panel.PLKkFe/site
dotnet build src/Test/ROH.Test -m:1 -nodeReuse:false --no-dependencies --no-restore -c Release
bash scripts/roh-realtime-smoke.sh --restart --no-restore --no-build -c Release
```

O teste da pausa com MongoDB independente passou em 136 casos por fase.
Dois casos exigem replica set. O primeiro filtro de autorização passou em
sete casos e ignorou dois sem MongoDB. A publicação local concluiu com
avisos de dependências NuGet. O Compose repassou um GUID fictício ao Site
em `podman compose -f compose.yml config`.

No Firefox headless com Marionette, a publicação Release e o MongoDB 7
rodaram em contêineres descartáveis com acesso em loopback. A verificação
usou JWTs de teste assinados localmente, sem passar pelo formulário de login.
A pré-renderização não expôs dados. Visitante e conta comum não viram o link
e receberam acesso negado ao abrir a rota. A conta autorizada selecionou
duas versões do mesmo mundo e viu os contadores correspondentes. Foram
verificados cancelamento, pausa, recarregamento e retomada. A troca do JWT
por um de conta comum antes de confirmar bloqueou a ação e ocultou os dados.

Após a correção do rótulo de versão no seletor, a verificação no Firefox
passou com os rótulos `qa · v2` e `qa · v1`. O teste adicional de inventário
usa os repositórios de chunk e terreno para salvar um chunk e duas revisões
sem assentamentos. Após interrupção de processos do MSBuild, a recompilação
com um único nó terminou sem erros. A execução final do script de integração
em separado aprovou 280/280 testes antes e depois de reiniciar PostgreSQL e
MongoDB em replica set, sem testes ignorados.

### Sandbox de arquitetura no Site em 27/12/2026

O Site registra `ArchitectWorker` como serviço hospedado, mas o sandbox só
fica ativo quando o ambiente é `Development`, a lista `ROH_WORLD_ADMIN_IDS`
e a chave de produção do JWT estão configuradas e `ROH_ARCHITECT_SANDBOX_WORLD`
contém um mundo. O Compose repassa a variável ao Blazor sem mudar o ambiente
para Development. O manifesto fixa as versões 1 de base, gerador e catálogo,
seed 42 e chunks de 256 m. O trabalhador executa a primeira verificação ao
iniciar e depois a cada minuto, com prazo de 20 segundos e lote de até oito
assentamentos. Ele apenas grava prévias em `world_settlements`; não executa
obras, não concede recursos e não agenda ciclos econômicos.

O painel `/Manager/World/WorldManager` mostra o estado do planejamento e
bloqueia o botão de aprovação quando o MongoDB não é um replica set. As ações
de revisão revalidam o JWT e a conta administrativa em `WorldAdminService`,
restritas ao mundo e versão do sandbox. Rejeitar um plano funciona em banco
independente; aprovar reconsulta território, revisão do chunk, recursos e
posições e só então aplica as duas estruturas em transação. Pausa bloqueia a
aprovação e novas propostas. A tela pede confirmação para aprovar, rejeitar,
pausar e retomar, e recarrega contadores e auditoria após uma aprovação.

```bash
dotnet build src/Site/ROH.Site/ROH.Site/ROH.Site.csproj --no-restore -c Debug
dotnet publish src/Site/ROH.Site/ROH.Site/ROH.Site.csproj --no-restore -c Release -o /tmp/opencode/roh-site-publish
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release --filter 'FullyQualifiedName~WorldAdminServiceTests|FullyQualifiedName~SettlementArchitectSchedulerTests'
bash scripts/roh-realtime-smoke.sh --restart --no-restore --no-build -c Release
```

A compilação Debug e a publicação Release do Site terminaram sem erros, com
avisos de dependências NuGet. O filtro focado passou em 9/9 testes nas duas
fases. A suíte completa passou em 286/286 antes e depois de reiniciar
PostgreSQL e MongoDB em replica set, sem testes ignorados. Os testes novos
cobrem sandbox desligado sem Development/mundo/administradores, rejeição a
escopos diferentes e revisão que exige administrador atual e replica set.

Na verificação com a publicação Release e MongoDB 7 em replica set
descartável, o Firefox headless via Marionette confirmou pré-renderização sem
dados, negação para visitante e jogador, alternância entre `qa · v2` e
`qa · v1`, proposta gerada pelo trabalhador com `forge_anvil` e `house_basic`,
cancelamento da rejeição, botão de aprovar desabilitado enquanto pausado e
reabilitado ao retomar, e bloqueio ao trocar o JWT administrativo por um de
jogador antes de confirmar. Após confirmar a aprovação como administrador, o
painel mostrou `Plano aplicado`, duas estruturas no contador e dois recibos,
e o MongoDB confirmou o débito exato de 26 de madeira e 28 de pedra. O
trabalhador registrou `Evaluated 1 settlement plans` no log do Site.

### Distribuição de assets no painel em 27/12/2026

O painel `/Manager/AssetArchitect/AssetArchitectManager` passou a expor o
catálogo de distribuição já existente no serviço de mundo, sem upload de
arquivos nem acesso à URL remota. `AssetArchitectAdminService` valida o JWT e
a conta em `ROH_ASSET_ARCHITECT_ADMIN_IDS` em toda leitura e publicação;
`AssetArchitectAdminRuntime` compartilha o mesmo banco Mongo (ou memória no
desenvolvimento) entre a fila de assets e os catálogos de distribuição.

Publicar um catálogo exige confirmação na tela e uma chamada explícita ao
serviço. `AssetDistributionCatalogBuilder` inclui apenas descritores
`Published`, normaliza a plataforma no ID do bundle e rejeita redistribuição
proibida, endereço ausente ou dependências ausentes/cíclicas. O armazenamento
`SaveCatalogAsync` agora recebe a plataforma explícita, de modo que catálogos
vazios também ficam persistidos sob o ID normalizado correto
(`standalone:roh-content:1`, por exemplo), em vez de cair em `standalone` por
não haver bundle. A tela exibe ID, versão, faixa de cliente, data, bundles,
SHA-256, tamanho e URL remota opcional.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet build src/Site/ROH.Site/ROH.Site/ROH.Site.csproj --no-restore -c Release
dotnet publish src/Site/ROH.Site/ROH.Site/ROH.Site.csproj --no-restore --no-build -c Release -p:PublishTrimmed=false -o /tmp/roh-asset-dist/site
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release --filter 'FullyQualifiedName~AssetArchitectAdminServiceTests|FullyQualifiedName~AssetArchitectTests'
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
```

Resultados observados:
- Filtro `AssetArchitectAdminServiceTests|AssetArchitectTests` em Release:
  `35/35` aprovados, `0` ignorados, nas duas fases após reiniciar PostgreSQL e
  MongoDB de nó único com replica set.
- Suíte completa em Release: `287/287` aprovados, `0` ignorados, antes e depois
  do reinício dos bancos.
- Build Release do Site concluiu com `0` erros e apenas os avisos NU1903 já
  existentes.
- Verificação no Firefox 162 headless via Marionette contra a publicação
  Release, Site em `Development` e MongoDB descartável confirmou:
  pré-renderização sem o bloco de distribuição; negação para visitante e para
  JWT de jogador comum; carregamento administrativo com a mensagem de catálogo
  ausente; confirmação seguida de cancelamento; publicação confirmada de um
  catálogo rascunho vazio (`Published roh-content v1 with 0 bundle(s).`),
  exibindo `roh-content v1`; recarga do catálogo mais recente; e limpeza da
  tela/negação ao trocar o JWT administrativo por um de jogador antes de
  recarregar. O MongoDB confirmou o documento
  `standalone:roh-content:1` com `Platform: "standalone"` e
  `CatalogVersion: 1`.

Limitações: a verificação de browser publicou um catálogo vazio (sem assets
publicados no banco descartável); a inclusão de um asset `Published` com hash,
tamanho e URL remota foi coberta pelo teste de integração Mongo
`AdminReviewerAndPublicationPersistInMongoAcrossRestart` e pelos testes de
`AssetArchitectTests`. A distribuição continua sendo somente metadados; upload
dos bundles e instalação no cliente Unity não fazem parte desta etapa.

### Operações de terreno nos planos dos arquitetos em 27/12/2026

`ArchitectObjective` ganhou `IncludeTerrainWorks` (padrão `false`), mantendo
planos existentes somente com construções. Quando habilitado, o
`DeterministicArchitectPlanner` emite passos de terreno determinísticos antes
das construções, com `MutationId` derivado de `(planId, seed, stepIndex)` e
`ArchitectPlanStep.Terrain` contendo uma edição semântica em metros locais:
`GradePad` (nivelamento), `PaintSurface` (superfície), `CarveOpening`
(abertura/caverna para Demon e Dwarven) e `Road` (para Human). O elenco de
passos continua limitado por `MaxOperationsPerPlan`; `PrefabId` desses passos é
um rótulo `terrain_*`.

`src/Service/ROH.Service.World/Architect/ArchitectTerrain.cs` converte a edição
para o grid do `TerrainPatchSpec` conectado ao `TerrainSandbox`, rejeitando
coordenadas não finitas, fora do chunk, altura inválida, camada inexistente ou
patch inválido antes de qualquer escrita. O `ArchitectExecutor` aceita um
`TerrainSandbox?` opcional no construtor. Sem sandbox conectado, os passos de
terreno são rejeitados como `Invalid`; com sandbox de outro dono, são negados
como `Denied`, preservando a proteção de lote de jogador.

O `TerrainSandbox` agora expõe preview sem mutação e sem consumir orçamento,
além de `PreviewPlannedAsync`/`ApplyPlannedAsync` internos que registram
`PlanId` e `PlanStepIndex` no documento append-only de `world_terrain`. O
`TerrainRepository` valida esses metadados na leitura, mantendo compatibilidade
com documentos antigos sem os campos, e lista mutações de um plano por
mundo/versão/chunk/arquiteto. O replay de terreno de plano exige o mesmo plano,
etapa, ator, revisão esperada e hash do comando; um comando bruto ou cópia
adulterada recebe `MutationIdReused`.

A reversão usa `ArchitectRollbackReport` e
`ArchitectExecutor.RollbackPlanDetailedAsync`: remove primeiro as estruturas do
plano e depois, se as mutações de terreno do plano forem contíguas e ainda
ocuparem o topo da história do chunk, acrescenta uma única reversão até a
revisão anterior ao primeiro patch. Edições externas no terreno fazem a
reversão retornar `Conflict`/`BlockedTerrainSteps` sem sobrescrever o estado
mais novo; repetir a reversão já concluída é no-op. `RollbackPlanAsync`
continua retornando a contagem de estruturas removidas para compatibilidade.

Validação executada:

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet build src/Service/ROH.Service.World/ROH.Service.World.csproj --no-restore -c Release
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release \
  --filter 'FullyQualifiedName~ArchitectTerrainTests|FullyQualifiedName~DemonArchitectTests|FullyQualifiedName~TerrainRepositoryTests|FullyQualifiedName~LlmArchitectPlannerTests|FullyQualifiedName~CulturalArchitectsAndSimulationTests'
bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Release
```

Resultados observados:
- Filtro focado em Release: `26/26` aprovados, `0` ignorados, antes e depois de
  reiniciar PostgreSQL e MongoDB descartáveis.
- Suíte completa em Release: `292/292` aprovados, `0` ignorados, antes e depois
  do reinício.
- `ArchitectTerrainTests` cobre determinismo por cultura, preview sem escrita,
  execução sem sandbox e com lote de outro dono, aplicação persistente de
  altura/pintura/buraco, replay após reinício sem duplicar custos, rejeição de
  replay adulterado, rejeição de edições inválidas (fora do chunk, camada
  inexistente e dimensão não finita) sem writes, reversão normal com
  restauração exata da base, repetição idempotente, bloqueio diante de edição
  externa e persistência Mongo dos metadados de plano após reinício.

Limitações: o `SettlementArchitectScheduler`, o sandbox do Site e o protocolo
isolado `WorldActionService` ainda planejam/expõem somente construções; a
revisão antes/depois com terreno no painel e a integração transacional com
aprovações de assentamento são a próxima etapa. O `LlmArchitectPlanner`
continua sem gerar passos de terreno e não está conectado a nenhum host. Não
há agendamento econômico ou execução automática de planos.
