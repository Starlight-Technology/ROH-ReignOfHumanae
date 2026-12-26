# PLAN.md — Reign of Humanæ: caminho para uma alpha jogável

**Estado:** plano de desenvolvimento, não um relatório de funcionalidades concluídas.  
**Direção:** Rodrigo é o diretor criativo e responsável pelas decisões finais.  
**Regra operacional:** aproximadamente 80% do esforço no ROH e 20% em testes incrementais do Nebula. Usar Codex, OpenCode ou Claude Code **um de cada vez** como agente profissional principal. O Nebula não é pré-requisito para o ROH.

Este documento define a ordem de implementação, as decisões de arquitetura propostas e os critérios verificáveis de entrega. Leia [AGENTS.md](AGENTS.md) antes de trabalhar. O código e os testes do checkout atual prevalecem sobre descrições desatualizadas; registre divergências sem reescrever componentes funcionais.

## 1. Visão e escopo

Construir um MMORPG original no qual personagens, jogadores, NPCs e territórios participam de um mundo persistente e dinâmico. O jogo deve ser divertido e utilizável antes de ser grande. Influências de design: Overgeared, Overlord e Shangri-La Frontier (NPCs com objetivos, progressão, economia, guildas e mundo que reage às ações); não reproduzir personagens, textos, níveis ou assets dessas obras. A lore e estética originais de ROH são a autoridade criativa.

Humanae compreende Human, Elf, Dwarf e Demon. Os perfis culturais seguem a lore: humanos versáteis e organizadores de vilas/rotas; elfos ligados à natureza e à agilidade; anões especialistas em mineração, força e fabricação; demônios associados a ambientes quentes e magia. Os valores de atributos e a geografia definitivos devem vir das fontes canônicas do projeto e da aprovação de Rodrigo. Não inventar lore definitiva para preencher lacunas.

### Primeira entrega jogável (vertical slice)

Uma região pequena, recomendação inicial: fronteira/assentamento demoníaco e área de exploração vizinha, com uma entrada de caverna e uma zona de construção. Não exigir os quatro territórios completos.

- [ ] Criar/selecionar personagem e autenticar; entrar pelo launcher Avalonia ou diretamente pelo cliente de desenvolvimento documentado.
- [ ] Dois clientes conectados simultaneamente, movimentação/interpolação e chat funcionais; desconectar e voltar com posição restaurada.
- [ ] Explorar a região sem buracos involuntários, bloqueios de navegação ou objetos flutuantes; ao entrar/sair de chunks, carregar/descarregar conteúdo sem perder estado.
- [ ] Combater pelo menos um tipo de criatura genérica, receber XP/loot, equipar um item, registrar saúde/recursos conforme regras autoritativas; oferecer uma missão simples completa.
- [ ] Colocar uma casa e um muro/modular em lote permitido, pagar recursos conforme regra testável, ver alteração nos dois clientes, sair e reiniciar servidor e cliente sem perder construção.
- [ ] Executar um plano do Demon Architect em sandbox: criar/ajustar uma área, vegetação, estrada, caverna ou construção usando ferramentas validadas; revisar antes/depois e aplicar alteração persistida.
- [ ] Build reproduzível do cliente, backend de teste documentado e roteiro de playtest realizado por humano.

Critério de pronto para alpha: demonstração ponta a ponta com os itens acima, resultados reais dos testes, sem perda de estado em reinício, sem bloqueadores P0/P1 conhecidos e sem depender de serviço de LLM para jogar. Não declarar o jogo pronto apenas porque compilou.

Fora da primeira entrega: quatro continentes completos, economia complexa, guerra em larga escala, arquitetura integral voxel, centenas de agentes LLM ativos, lançamento comercial, geração irrestrita de assets e reescrita de sistemas já funcionais.

## 2. Estado conhecido e auditoria inicial

Base de referência: master inspecionada em 23/12/2026 (c26c0106). Verificar novamente ao iniciar trabalho; não assumir que toda documentação reflete o comportamento executado.

- Backend .NET 10, Gateway, APIs/serviços gRPC, PostgreSQL, MongoDB, Redis, MessagePack/WebSockets. Preservar autenticação, regras autoritativas de posição, sessão única e compatibilidade de contratos. O relatório [realtime](docs/realtime-persistence-chat-report.md) descreve restauração de posição/chat e limitações de escala horizontal, mas deve ser confirmado em execução.
- Unity: `src/Unity/ReignOfHumanae.Unity`, versão observada 6000.6.7f1; respeitar ProjectVersion.txt, HDRP e IL2CPP/.NET Standard 2.1. Não atualizar Unity automaticamente.
- O pacote UPM `src/Unity/ROH.WorldBuilder` (versão 0.1.0 observada) já contém WorldBuilderGenerator, WorldBuilderWindow, perfis, regiões e marcador de mundo. Seu [README](src/Unity/ROH.WorldBuilder/README.md) descreve terreno determinístico por seed/coordenadas, camadas de bioma, árvores, rios/lagos, cavernas por holes/meshes/colliders, máscaras de região e validação NavMesh. É **a base**, não uma funcionalidade a recriar. As operações são atualmente voltadas à autoria no Editor, síncronas para a região e com limitações de clipping de chunks e precisão espacial. Conferir implementação, testes e assets disponíveis antes de expandir.
- O projeto `src/Service/ROH.Service.World` já existe; inspecionar antes de adicionar qualquer serviço/contexto homônimo. Nomes dos módulos abaixo são responsabilidades lógicas propostas, não uma ordem para criar muitos microsserviços.
- Launcher Avalonia usa aplicação compartilhada com launcher MAUI legado; priorizar Avalonia e não reintroduzir MAUI como requisito de desenvolvimento Linux.
- CI .NET 10 deve inicializar Corona (submódulo); o workflow documentado exclui MAUI apenas da solução temporária do runner, não do repositório. Confirmar checks atuais.

**Tarefa P0 inicial:** inventariar projetos, código, cenas/Assets, catálogo de prefabs e scripts de build; verificar CI, configurações de rede e serviços de teste; rodar baseline de testes backend e Unity (quando disponível), registrar falhas preexistentes e identificar o menor caminho para o vertical slice. Não substituir sistemas sem evidência.

## 3. Arquitetura alvo: Living World Engine

Separar quatro responsabilidades, mantendo contratos pequenos e reaproveitando código existente:

1. **World Engine / WorldService:** autoridade sobre chunks, objetos, mutações, permissões, ownership, versões, estado atual e histórico. Implementação .NET e dados independentes do Unity/LLM.
2. **World Builder / Generation:** geração procedural determinística, catálogo de materiais/prefabs, relevo, texturas, vegetação, estradas/ponte, água e cavernas; ampliar o pacote existente e extrair regras puras testáveis quando necessário. Unity faz adaptação/renderização; não duplicar regras de gameplay no cliente.
3. **Editor Bridge:** operações de autoria e inspeção do Unity, preview, exportação e automação de builds/testes. Consumido por humano ou agentes desenvolvedores. Não expor execução genérica de código, filesystem ou terminal a NPCs.
4. **Architect Engine:** agente planejador por território; seleciona ferramentas declarativas limitadas e objetivos de longo prazo; um executor valida e aplica alterações. Pode funcionar sem LLM pelo planejador determinístico.

Fluxo:
```text
Rodrigo / agente de desenvolvimento -> Editor Bridge -> WorldBuilder
NPC Architect -> plano estruturado -> validador -> World Engine
Jogador -> Gateway autenticado -> Building/World Engine
World Engine -> armazenamento durável + versões -> sync -> clientes Unity
```

Não criar dependência do ROH em Nebula, Codex, OpenCode ou Claude Code em tempo de execução. O provedor de planejamento é substituível (interface de domínio, adaptador Ollama/local, API externa opcional ou Nebula no futuro); proteger segredos no servidor. O servidor do jogo deve iniciar e continuar jogável se o provedor estiver offline. LLM nunca é autoridade de estado, física, inventário, autorização ou economia.

### 3.1 Persistência e streaming

Separar o mundo base versionado (seed/versão de geração + assets exportados) das mudanças ocorridas durante o jogo. Dividir por `WorldId + ChunkX + ChunkZ` em coordenadas globais; tamanho inicial avaliado: 256 x 256 metros, configurável. Definir referência espacial, fronteiras, coordenadas negativas, world origin e posição local no contrato. Não assumir que a escala do Terrain Unity ou geoprojeção GEO do jogador seja a mesma do armazenamento de chunks. Chunks vizinhos devem compartilhar amostras de borda.

Modelo conceitual (validar tipos e nomes conforme padrões atuais):
- WorldManifest: WorldId, baseVersion, generatorVersion, seed, chunkSize, coordenadas/origem, versão do catálogo de assets.
- ChunkSnapshot: chave do mundo/chunk, revisão monotônica, revisão da base, blobs/patches versionados de heightmap/alphamap/holes/detalhes, versão do esquema, hash, objetos relevantes.
- WorldObject: ID estável, prefabId estável do catálogo, transform, bounds, owner (NPC/personagem/guilda/sistema), health/state/status, revisão, created/updated, referência aos chunks que intercepta.
- WorldMutation: ID idempotente, actorId/tipo, worldId, affectedChunks, expected revisions, operação tipada, before/after ou referência de backup, resultado e timestamp. Remoções precisam de tombstones/versionamento para não ressurgirem após reconnect.
- Territory/LandClaim: titularidade, limites, permissões, reservas de construção, regras e zonas protegidas.

Proposta inicial de dados: PostgreSQL para propriedade/permissões/economia/inventário e transações relacionais; MongoDB para snapshots, patches e estado de objetos do mundo (reavaliar após medir tamanho, limites de documento e necessidades transacionais); Redis apenas cache, interesse espacial e sinalização transitória. Dados binários grandes, se necessários, são blobs versionados separados (metadados, hash e limites de tamanho). Não persistir cada pixel/grama como documento individual, nem salvar cena Unity inteira a cada alteração. Definir uma única fonte autoritativa por entidade e limites de consistência entre bancos; evitar débito duplicado ou construção sem recursos por falha parcial. Usar transação/reserva e outbox/idempotência ou compensação testada quando cruzar stores.

A inicialização aplica base + snapshot/patches + objetos. Operações são append-only/auditáveis com snapshots periódicos e compactação planejada; rollback é uma operação validada, não apagar histórico. Atualizar todos os chunks afetados de forma consistente; usar controle otimista/retry limitado ou coordenação transacional para operações multi-chunk. Garantir bordas, impedir dois agentes de modificar a mesma revisão e preservar backups.

Distribuir snapshots por endpoint apropriado (gRPC/HTTP conforme tamanho); WebSocket + MessagePack para deltas a clientes interessados. Cliente informa revisão conhecida, recupera lacunas por snapshot/deltas e trata duplicatas/reordenação. Nunca transmitir mapa inteiro em uma construção. Servidor valida movimento, uso e colisões a partir de dados autoritativos; cliente não pode declarar sua própria colisão ou vitória. Gerar representação de colisão/ocupação compartilhável e testá-la, com orçamento de atualização de colliders/NavMesh; não depender de Unity gráfico no servidor .NET.

Testes essenciais: igualdade de seed e bordas, versão base diferente, coordenadas negativas, concorrência, duplicatas, falha/retry, restart, reconnect, interesse espacial, remoção e rollback; duas instâncias de cliente observam a mesma revisão. Medir custo de snapshot/delta, tempo de carregar e aplicar chunk, GC, disco, RAM, draw calls, CPU/GPU, NavMesh e colisão antes de ampliar.

### 3.2 Construção (NPCs e jogadores)

Uma pipeline de comandos de domínio compartilhada: Place/Remove/Repair/Upgrade e alterações de terreno autorizadas; regras diferenciam papéis. Não confiar em owner, custo, posição ou HP enviados pelo cliente/LLM.

Fluxo jogador: selecionar peça/catálogo -> preview/ghost local -> autorização do servidor -> validar território, inclinação, suporte, interseção/bounds, zonas protegidas, recursos, distância de interação, limites e revisão -> aplicar de forma atômica e idempotente -> persistir -> distribuir deltas -> confirmar ou rejeitar com código de erro. No MVP: lote próprio e casa/muro modulares pré-aprovados, sem destruição de propriedade alheia. Depois: guildas, venda/compra de terrenos, manutenção, reparos, reforço, fazendas, fortalezas, destruição/cerco sob regras.

Construções modulares/prefabs compartilhados com IDs estáveis, versão, colliders, pontos de encaixe, custo, categoria, bioma e restrições. Distinguir vegetação visual determinística de árvores/recursos coletáveis com ID/estado persistente. Editar terreno em runtime com patches de altitude, splatmaps, detalhes e máscara holes; cavernas por geometria/túneis com collider e entradas; Terrain heightmap não permite escavação 3D arbitrária. Voxels são pesquisa futura, não migração obrigatória. Estradas por spline/path e inclinação, meshes e/ou paint; validar caminhabilidade e conexões.

### 3.3 Editor Bridge e automação Unity

Usar as APIs oficiais do Editor e abstrair geradores existentes. Primeiro implementar interface local testável/CLI por método estático do Editor, depois MCP ou API localhost autenticada se justificar. Não confundir ações de Editor (assets/cenas persistidos com Undo/Save/preview e controle de versão) com ações do mundo live (mutações persistidas no backend). Não editar YAML Unity, GUIDs ou .meta manualmente para gerar nível; preferir APIs Unity, preservar referências, respeitar assets licenciados e Git LFS existente. Evitar várias instâncias Unity editando o mesmo checkout.

Catálogo candidato de ferramentas tipadas:
- Inspect: terrain.inspect (bounds, coord, slope, layers, sample), region.inspect, asset.catalog, object.query, navmesh.validate, scene.screenshot (quando houver GPU/Editor).
- Terrain: terrain.sculpt, terrain.paint, terrain.holes; vegetation.generate; water.generate; cave.generate; road.create; prefab.place/remove; region.preview.
- Edit workflow: world.plan, world.validate, world.preview, world.apply, world.rollback; scene.save/export, navmesh.bake.
- Developer: game.build, game.test, logs.read; separar do catálogo runtime dos NPCs.

Pedidos estruturados com schema (versão, seed, mundo/região, parâmetros, limites, revisões esperadas); validar formato/tamanhos/permit-list, não executar C# ou shell vindo da LLM. Resolver IDs do catálogo para assets autorizados; caso falte asset, reportar, usar placeholder aprovado e abrir tarefa de arte. Mostrar preview/diff com lista de operações, invasões, conflitos e custo; humano aprova changeset de alto impacto. Implementar dry-run, Undo/rollback e logs.

Exemplo de integração futura (nome de método ilustrativo, confirmar implementação e caminho local):
```bash
"$UNITY" -batchmode -projectPath "$UNITY_PROJECT" \
  -executeMethod ROH.Editor.WorldBuilder.Generate \
  -logFile "$LOG_DIR/world-builder.log" -quit
```
Builds especificam alvo/perfil; testes Unity EditMode/PlayMode via Test Framework e logs/XML, captura visual quando disponível. Não declarar validação visual com -nographics. Se Unity/SDK/licença/GPU ausente, marcar bloqueio e publicar comando reproducível, não alegar execução.

## 4. Arquitetos e mundo vivo

Quatro perfis culturais independentes, **mesma engine**:
- Demon Architect: assentamentos em ambientes quentes/vulcânicos, pedra/obsidiana e arquitetura própria, cavernas, fortalezas, rotas e flora apropriada.
- Elven Architect: florestas, preservação ambiental, santuários, cidades integradas às árvores e caminhos naturais.
- Dwarven Architect: mineração, forjas, montanhas, túneis, cidades subterrâneas e fortalezas de pedra.
- Human Architect: vilas, fazendas, estradas comerciais, castelos, muralhas e expansão urbana.

Esses são perfis iniciais configuráveis, não lore canônica nova. Um arquiteto/território como MVP; reutilizar configuração cultural e asset catalog. Em expansão: NPC governador, agricultor, comerciante, ferreiro, comandante, explorador, coletor, trabalhadores e guildas. Simulação de necessidade populacional, oferta/demanda, trabalho, recursos, conflitos territoriais e crescimento, respeitando o lore e permissões.

Separar:
- Development Mode: humano define objetivo e território, gera/prototipa cenário sem economia; preview e revisão obrigatórios para aplicação versionada. Não é um NPC invencível que edita produção.
- Live World Mode: NPC pede ações limitadas por propriedade, orçamento/recursos, disponibilidade de trabalhadores, tempo simulado, densidade, zonas protegidas e regras de jogo; nunca sobrescreve terreno/construções de jogador sem mecânica autorizada. Operações irreversíveis ou massivas exigem aprovação administrativa; rollback e kill switch para agente.
- Offline Simulation: ticks/agenda limitada, snapshot do estado abstrato, eventos/processos idempotentes; não instanciar todos os NPCs/Unity nem fazer inferência a cada frame. Atividades comuns por máquinas de estado/BT/Utility AI; LLM apenas planejamento ocasional. Limitar inferências/tokens, tempo, retries, concorrência por região e número de mutações. Na falha, fallback seguro ou tarefa pendente. Nenhum segredo no prompt; output do provedor não confiável.

Primeiro objetivo de aceitação: com seed fixa, perfil Demon e objetivo limitado (assentamento pequeno com caminho e vegetação), executor produz mudanças válidas ou rejeita plano inválido, apresenta preview, aplica uma vez, recarrega após restart com mesmo resultado e respeita lote do jogador. Repetir com planejador determinístico antes de ligar LLM. Depois habilitar planejamento opt-in com provedor substituível e avaliação de qualidade, custo, latência e taxa de rejeição.

## 5. Backlog ordenado e marcos de entrega

Status inicial: pendente até verificação; itens existentes podem ser confirmados e riscados com evidência, nunca reimplementados por rotina. Prioridade P0 bloqueia alpha, P1 complementa, P2 expansão. Cada tarefa deve caber em uma PR ou ser dividida em incrementos.

| ID | Prioridade | Entrega | Aceite mínimo |
|---|---|---|---|
| ROH-001 | P0 | Auditoria/baseline backend, Unity, CI e launcher | Matriz funcional/pendente, logs/comandos, blockers, referências a código e testes |
| ROH-002 | P0 | Smoke test multiplayer (login/character, posição, chat, reconnect) | Dois clientes e persistência; testes existentes preservados, falhas explicitadas |
| ROH-003 | P0 | Contratos do mundo/versionamento/coords/catálogo | DTOs compatíveis, testes de coordenadas e versões; decisão de storage documentada |
| ROH-004 | P0 | Snapshot e repositório de chunk/objeto | Teste integração de save/load/restart, sem Redis como fonte durável |
| ROH-005 | P0 | Aplicar mutações e sincronizar chunks | Revisão/ids, idempotência, concorrência, re-sync, limites e autenticação |
| ROH-006 | P0 | Loader Unity + catálogo de prefabs persistentes | Streaming, prefab instantiate/unload, dois clientes, bordas e colisões |
| ROH-007 | P0 | Construção inicial de jogador | Casa/muro, preview/aprovação, recursos e permissões, persistência e rejeições |
| ROH-008 | P0 | Patches de terrain e rollback | Height/paint/holes/detalhes, preservação de chunks/base, restart |
| ROH-009 | P0 | Refatorar extensão procedural do WorldBuilder | Reutilizar package, geração incremental determinística, estradas/construções, vegetação e cavernas; testes/preview |
| ROH-010 | P0 | Editor Bridge mínimo + validação | CLI/tools tipadas, dry-run/preview, exportação, logs, testes sem shell livre |
| ROH-011 | P0 | Loop gameplay mínimo | Criatura, combate/HP, XP, loot, inventário/equipamento, respawn e missão simples; autoridade server |
| ROH-012 | P0 | Demon Architect sem LLM | Plano configurável, operações limitadas, aprovação/replay/rollback, cenário persistente |
| ROH-013 | P1 | Adapter LLM de planejamento | Interface provider, Ollama/API opcional, teste fake, timeout/fallback, orçamento, jogo sem LLM |
| ROH-014 | P0 | Vertical slice e release alpha de teste | Checklist seção 1, build cliente/servidores, playtest humano e registro de desempenho |
| ROH-015 | P1 | Elven, Dwarven, Human Architect | Perfis compartilhando ferramentas, testes de regras culturais e conflitos |
| ROH-016 | P1 | Ciclo vivo de recursos/trabalho/reparos | Tick abstrato, persistência, quotas e limites, sem jogadores online |
| ROH-017 | P2 | Guildas, propriedade/mercado, cidades, rotas | Permissões e economia confiáveis; aprovação de game design |
| ROH-018 | P2 | Escala/load tests, simulação distribuída | Benchmarks por região, coordenadas extensas, políticas de recuperação |
| ROH-019 | P1 | Asset Architect: catálogo semântico, resolução, geração, validação e distribuição | Catálogo pesquisável, resolução determinística, fila persistente idempotente, geradores procedurais/Blender opcional, validação HDRP/licença/VRAM, aprovação/publicação supervisionada, painel admin e bundles remotos versionados; não bloqueia alpha |

ROH-003 depende de 001; 004–008 implementam o núcleo e percorrem integração vertical incremental. 009–010 aproveitam WorldBuilder existente e podem ser fatiados sem bloquear 011 quando apropriado (mas só um agente profissional escreve por vez). 012 usa contratos/validador/geração já testados; 013 não pode bloquear 014. ROH-019 amplia o WorldBuilder e o serviço de mundo sem tornar alpha dependente de LLM, Blender ou asset externo. Priorizar bloqueadores do caminho crítico e não executar a lista cegamente se a auditoria indicar ordem melhor; documentar mudança.

### Sprint inicial de 30 dias (meta, não prazo garantido)

- Semana 1: 001–002, riscos e testes de baseline, estabilizar launcher/cliente e definir contratos 003. Nebula apenas leitura e relatórios.
- Semana 2: 003–006, primeiro chunk e prefab persistente; smoke/reconnect/restart. Nebula roda comandos de teste permitidos em checkout próprio.
- Semana 3: 007–010 em recortes mínimos, inicialmente ferramentas determinísticas existentes; avançar 011 em incrementos. Nebula corrige pequenas falhas em branch de teste após avaliação.
- Semana 4: 011–012 e preparação de 014; primeiro playtest, orçamento de performance, backlog revisado. 013 apenas se a base estiver estável. Nebula tenta tarefa supervisionada simples, sem obrigação de evoluir na mesma velocidade.

Ao terminar o sprint, publicar o resultado real e replanejar o restante. Não sacrificar consistência do backend nem prometer prazo sem validação.

## 6. Execução pelos agentes de desenvolvimento

Codex é opção principal; alternar com OpenCode e Claude Code conforme disponibilidade, orçamento e especialidade. Não comprar assinaturas/usar APIs pagas sem decisão do proprietário. Um único agente profissional faz alterações por vez. A cada troca, sincronizar branch, ler PLAN.md/AGENTS.md, última PR, testes e registro de progresso. Se usar um agente como revisor, iniciar somente após terminar e registrar a execução do anterior. Usar branch/worktree separado para a tarefa; Nebula pode trabalhar em sandbox separado de tarefas pequenas, sem tocar os arquivos que o profissional está alterando.

Ciclo: selecionar ID mais prioritário pronto -> inspecionar código, instruções e testes -> plano de implementação curto com escopo e critérios -> implementar incremento -> compilar/testar -> revisar diff/contratos/riscos -> atualizar progresso -> criar commit local ao finalizar cada etapa. Push e abertura de PR exigem autorização separada. Aguardar aprovação humana para merge/release. Em sessões longas, trabalhar continuamente em incrementos verificáveis enquanto houver orçamento e tarefas prontas, respeitando encerramento, limite de tentativas e bloqueios. Não gastar toda a cota repetindo falhas, nem produzir trabalho especulativo fora do escopo.

Exemplos de execução manual (adaptar CLI, configurações e permissões instaladas; usar apenas uma opção de cada vez):
```bash
git worktree add ../ROH-task -b ai/roh-001 master
cd ../ROH-task
git submodule update --init --recursive
codex exec --sandbox workspace-write "Leia AGENTS.md e PLAN.md; execute o próximo item P0 pronto e registre testes."
# Alternativas em uma sessão posterior, com branch/checkout consistente:
# opencode run "Leia AGENTS.md e PLAN.md; execute o próximo item P0 pronto."
# claude -p "Leia AGENTS.md e PLAN.md; execute o próximo item P0 pronto."
```

Registros: cada PR descreve IDs, escopo, critérios atendidos, comandos executados/resultados, riscos e bloqueios, decisões de design e tarefas subsequentes. No PLAN.md, manter seção 8 com estado real ou link para issues/PRs; não marcar feito por apenas gerar código. Se a compilação não puder ser rodada por falta de SDK/licença, deixar instruções e status não validado.

Setup: máquina principal Fedora/Unity para HDRP, edição visual, build, playtest; servidor Debian/Nebula para tarefas CLI leves, backend de desenvolvimento, testes e planejamento de baixa frequência conforme RAM disponível; GitHub Actions para CI. Usar Podman/Docker conforme local, não extrapolar privilégios. Não executar Unity pesado junto com demais workloads em hardware limitado. Nenhum acesso direto a produção, dados reais de jogadores ou credenciais de deploy por agentes experimentais.

## 7. Evolução progressiva do Nebula

Nebula é um projeto paralelo em desenvolvimento, **ainda não confiável para coordenar ou construir todo o ROH**. Testes no próprio servidor, num clone/worktree e banco separados, tarefas com critérios de aceite e logs. O ROH não depende disso; o Nebula pode aprender com tarefas reais e falhas documentadas.

| Nível | Tarefa | Gate de promoção |
|---|---|---|
| N0 | Ler documentação, código, estrutura; explicar fluxo | Referências corretas, sem inventar arquivos/resultados |
| N1 | Ler logs, diagnosticar erros e sugerir correção | Causa sustentada por evidência; sem executar alterações não autorizadas |
| N2 | Build/test em ambiente de dev isolado | Comandos/exit code/log confiáveis, timeout/cancelamento, sem alteração externa |
| N3 | Bug simples/documentação em branch própria | Diff restrito, testes e revisão humana/profissional; não regredir |
| N4 | Funcionalidade pequena com contrato e testes | Entrega reproduzível com revisão e aceite, recuperação de falhas |
| N5 | Preparar/revisar PRs | Rastreabilidade do commit, evidência dos checks, permissões controladas; sem auto-merge |
| N6 | Coordenar tarefas e outros agentes | Fila, leases, orçamento, política de aprovação, interrupção/retry; provar em sandbox antes de qualquer ampliação |

Promover somente após resultados consistentes em múltiplas tarefas reais (por exemplo, três sucessos consecutivos revisados no nível atual) e avaliação humana. Rebaixar se houver loops, alucinação de aprendizagem, diffs fora de escopo, falhas de segurança ou relatórios de teste incorretos. Nunca liberar credenciais/terminal irrestrito para atingir autonomia. O integrador opcional futuro pode chamar ferramentas de desenvolvimento, gerir uma fila e distribuir tarefas; não implementar orquestrador no ROH antes de a base do jogo estar pronta. Separar agentes CI/desenvolvimento dos NPCs; identidades, permissões e providers distintos.

## 8. Registro inicial de execução

| Data/PR | Item | Estado | Evidência ou próximo passo |
|---|---|---|---|
| 2026-12-23 | Planejamento | Proposto | Este documento; começar por ROH-001 e manter demais itens pendentes até confirmar código/testes. |
| 2026-12-23 · `ddcee9c1` | ROH-001 | Auditoria concluída | [Matriz, comandos e bloqueios](docs/roh-baseline.md). Base 5a9f6b34. Unity sem licença válida, cenas ignoradas. |
| 2026-12-23 · `19e4d8bd` | ROH-002 | Backend validado, Unity pendente | Login HTTP, dois WebSockets, PostgreSQL, gRPC, publicação de vizinhos, chat, MongoDB, reconexão e reinício. Correções de movimento e mundo. [Roteiro e limites](docs/roh-baseline.md). |
| 2026-12-23 · `dff92278` | ROH-003 | Contratos .NET validados | Manifesto, coordenadas, versões e catálogo em StandardModels, 12 testes. Confirmar catálogo real e serialização IL2CPP na ROH-006. |
| 2026-12-23 · `8e48edbd` | ROH-004 | Aceite de persistência de um chunk atendido | ChunkRepository em ROH.Service.World. Concorrência e recuperação da revisão 3 após reinício. 129/129 Debug e Release antes e depois de reiniciar os bancos, launcher 2/2 Release. Próxima ROH-005, comandos autorizados e idempotentes. |
| 2026-12-23 · `8c65bb1d` | ROH-005 | Sandbox interno validado, transporte pendente | Branch ai/roh-005-chunk-sync. Colocação autorizada, gravação atômica, repetição e sincronização de duas réplicas em memória. 19/19 de mundo e 135/135 do backend em Debug e Release antes e após reiniciar os bancos. Launcher Release 2/2. [Evidências e limites](docs/roh-baseline.md#roh-005--colocação-e-sincronização-de-um-chunk-em-sandbox). Próximo passo requer confirmação para novas mensagens WebSocket/MessagePack. |
| 2026-12-23 · `340525fc` | ROH-005 | Transporte em testes validado | Dois WebSockets em loopback, convergência de 513 objetos, repetição após reconexão e reinício. 142/142 em Debug e Release nas duas fases. [Teste e limites](docs/roh-baseline.md#roh-005--transporte-isolado). Habilitação no Gateway de desenvolvimento aguarda aprovação. |
| 2026-12-23 | ROH-006 | Carregador validado em isolamento | Branch ai/roh-006-prefab-loader. Unity 6000.6.7f1 com licença disponível. PlayMode 2/2 em projeto temporário, EditMode principal sem testes. Duas réplicas .NET com 513 instâncias cada, 144/144 Debug e Release antes e após reinício, launcher 2/2. [Resultados e pendências](docs/roh-baseline.md#roh-006--carregamento-incremental-de-prefabs). Faltam catálogo aprovado, streaming por proximidade e ligação da rede à cena com dois clientes Unity. |
| 2026-12-23 | ROH-006 | Streaming por proximidade validado no cliente | `ChunkInterest` e `ChunkStreamer<T>` selecionam chunks por posição, distribuem orçamento e descarregam antes de reabrir. Testes focados 9/9, PlayMode 3/3, backend 151/151 em Debug e Release antes e após reiniciar os bancos, launcher 2/2. [Evidências](docs/roh-baseline.md#streaming-por-proximidade-em-23122026). Faltam catálogo aprovado, ligação à rede/cena e dois clientes Unity. |
| 2026-12-23 | ROH-005 | Transporte habilitado no Gateway de desenvolvimento | `ChunkSandbox` opt-in apenas em Development; DTOs em StandardModels; handler usa eventos `Smoke.*` com paginação e teto de 64 KiB. Gateway padrão e produção ignoram a seção. Backend 156/156 em Debug e Release antes e após reiniciar os bancos, launcher Release 2/2, PlayMode 3/3. [Evidências](docs/roh-baseline.md#transporte-no-gateway-de-desenvolvimento-em-23122026). Faltam catálogo aprovado e ligação do cliente Unity à cena/rede. |
| 2026-12-23 | ROH-006 | Cliente de chunks e ponte realtime validados | `ChunkClientSession`, codec MessagePack e `ChunkRealtimeClient` tratam snapshots/deltas paginados, revisão zero, resync limitado, 64 KiB e reconexão; ponte `ChunkRealtimeSocket` integrada ao WebSocketService. Focados 16/16, PlayMode 4/4, compilação Unity principal sem erros CS, backend 170/170 Debug/Release antes e após reinício, launcher Release 2/2. [Evidências](docs/roh-baseline.md#cliente-de-chunks-e-ponte-realtime-em-23122026). Faltam catálogo artístico aprovado, bootstrap da cena `MainWorld` e dois clientes Unity simultâneos. |
| 2026-12-23 | ROH-008 | Patches de terreno e rollback duráveis | `TerrainPatchSpec`, codec determinístico SHA-256 e `TerrainPatchEngine` aplicam altura/paint/holes/detalhes em cópia; `TerrainRepository` guarda revisões append-only por mundo/base/chunk e `TerrainSandbox` valida dono, compatibilidade, limite de 16 ops/s, idempotência, conflitos e rollback para revisão alvo ou base sem apagar histórico. Testes de mundo 58/58 com Mongo reiniciado, backend 179/179 Debug/Release antes e após reinício, launcher Release 2/2. [Evidências](docs/roh-baseline.md#patches-de-terreno-e-rollback-em-23122026). Faltam transporte/renderização Unity do terreno e aplicação multi-chunk/streaming. |
| 2026-12-24 | ROH-009 | Núcleo procedural do WorldBuilder refatorado | Núcleo puro em `ROH.WorldBuilder/Runtime/Core` (`WorldSampler`, `WorldRoadPlanner`, `WorldBuildingPadPlanner`, `IncrementalChunkQueue`) com coordenadas double-precision, bordas exatas em coordenadas negativas, estradas Catmull-Rom com validação de inclinação, pads de construção com validação de inclinação/água/estrada/sobreposição, fila incremental por orçamento e preview dry-run. `WorldBuilderGenerator` delega amostragem ao núcleo, expõe `PreviewRegion`/`StartIncremental` e gera malhas de estrada, splatmap opcional e marcadores de pad preservando compatibilidade com `.asset` existentes. 10/10 `WorldBuilderCoreTests` sem avisos CS e compilação Unity 6000.6.7f1 (0 erros CS). [Evidências](docs/roh-baseline.md#refatoracao-procedural-do-worldbuilder-em-24122026). Falta validação visual em cena HDRP com GPU e assets artísticos aprovados. |
| 2026-12-24 | ROH-007 | Pipeline autoritativa de construção compartilhada | `BuildingContracts.cs`, `BuildingCatalog`, `MongoBuildingStore` e `BuildingPipeline` unificam `Place/Remove/Repair/Upgrade` com preview dry-run, propriedade de lote, proteção de lotes de jogador contra NPCs, validação de distância/inclinação/limites/ocupação/revisão, débito/reembolso atômico, idempotência, detecção de reuso de MutationId, tombstones e persistência MongoDB (`WMajority`). `scripts/roh-world-restart.sh`: 71/71 antes e depois do reinício do MongoDB. [Evidências](docs/roh-baseline.md#pipeline-de-construcao-de-jogador-em-24122026). Faltam transporte WebSocket dedicado e ghost preview/assets aprovados no Unity. |
| 2026-12-24 | ROH-010 | Editor Bridge tipado e seguro | `EditorBridgeContracts` e `EditorBridgeDispatcher` separam escopo `Developer` e `RuntimeNpc`, validam schemas/limites/ativos do catálogo, bloqueiam path traversal, parâmetros extras e shell/C# livre, suportam dry-run, rollback e auditoria. `WorldBuilderEditorBridge.ExecuteFromCommandLine` expõe ações `region.preview` e `region.generate` via batchmode Unity com paths restritos a `Assets/`. 3/3 `EditorBridgeTests` e compilação Unity 6000.6.7f1 (0 erros CS). [Evidências](docs/roh-baseline.md#editor-bridge-tipado-em-24122026). Falta exposição HTTP/MCP opcional se necessária. |
| 2026-12-24 | ROH-011 | Loop mínimo de gameplay autoritativo | `GameplayContracts`, `GameplayEngine` e `MongoGameplayStore` implementam combate melee validado (alcance, cooldown, idempotência), HP/XP/level-up, loot determinístico, inventário, equipamento (arma/armadura), consumível de cura, respawn temporizado e missão completa (`NotStarted -> Active -> ReadyToTurnIn -> Completed`) com persistência MongoDB (`WMajority`). `scripts/roh-world-restart.sh`: 76/76 antes e depois do reinício do MongoDB. [Evidências](docs/roh-baseline.md#loop-minimo-de-gameplay-em-24122026). Faltam ligação ao transporte do cliente Unity, animações e balanceamento canônico. |
| 2026-12-24 | ROH-012 | Demon Architect determinístico (sem LLM) | `ArchitectContracts`, `DeterministicArchitectPlanner` e `ArchitectExecutor` geram planos reproduzíveis por seed com `MutationId` derivado por SHA-256 e executam tudo pela mesma `BuildingPipeline` dos jogadores. Suporta preview dry-run, replay idempotente, rollback seletivo, limite de operações, aprovação humana em `LiveWorld`, kill switch e proteção estrita de lotes de jogador (`ProtectedZone`). 2/2 `DemonArchitectTests`. [Evidências](docs/roh-baseline.md#demon-architect-deterministico-em-24122026). |
| 2026-12-24 | ROH-013 | Adaptador LLM opt-in com fallback determinístico | `IArchitectModelClient`, `OllamaArchitectModelClient` (desabilitado por padrão, sem segredos) e `LlmArchitectPlanner` validam JSON/catálogo/limites, aplicam timeout, retries e orçamento por hora e recaem automaticamente no `DeterministicArchitectPlanner`. 2/2 `LlmArchitectPlannerTests` com cliente fake. [Evidências](docs/roh-baseline.md#adaptador-llm-opt-in-em-24122026). |
| 2026-12-24 | ROH-015 / ROH-016 | Perfis Elven/Dwarven/Human e simulação offline | Os quatro perfis culturais (`Demon`, `Elven`, `Dwarven`, `Human`) compartilham o mesmo motor e respeitam fronteiras territoriais protegidas. `LivingWorldSimulator` e `MongoSettlementStore` executam ticks abstratos idempotentes sem jogadores online (coleta de recursos + reparo limitado pela `BuildingPipeline` e cota por tick). `scripts/roh-world-restart.sh`: 83/83 antes e depois do reinício do MongoDB. [Evidências](docs/roh-baseline.md#arquitetos-culturais-e-simulacao-offline-em-24122026). |
| 2026-12-24 | ROH-018 | Escala, coordenadas extensas e recuperação | `CreditResourcesOnceAsync` com `AppliedOperations` e retry limitado no `MongoBuildingStore`; lease por tick com fencing de owner, expiração e avanço CAS no `MongoSettlementStore`/`LivingWorldSimulator` (`LeaseBusy`, retry após falha transitória sem duplicar crédito ou reparo). Testes de carga cobrem previews de regiões 4x4, 12x12 e 20x20, lote de 64 construções, coordenadas distantes (`±8.000.000` chunks e `±12,5/~18,75 milhões` de metros) e limites do `WorldManifest`. `roh-world-restart.sh`: 89/89 antes/depois; backend com PostgreSQL/MongoDB: 210/210 Debug e Release antes/depois do reinício. [Evidências](docs/roh-baseline.md#escala-coordenadas-extensas-e-recuperacao-em-24122026). Benchmarks são smoke locais, não prova de capacidade de produção. |
| 2026-12-24 | ROH-019 | Asset Architect (sem LLM, offline-first) | `AssetCatalog`/`UnityAssetManifestImporter`, `AssetResolver`, `AssetValidator`, fila durável em memória/Mongo `AssetArchitectSystem`, `AssetComposition`, `RaceArtDirectionProfiles`, `AssetPreview`, `AssetDistribution*`, `ROH.Service.World.AssetArchitect` bridge tipada e cliente Unity `AssetBundleDistributionClient`. Geradores determinísticos no `ROH.WorldBuilder` cobrem rochas/minerais, vegetação, vulcões/crateras, lava, estradas/pontes, cavernas/túneis, arquitetura modular, casas e texturas/PBR. Unity batchmode compilou, gerou meshes/materiais/prefabs/texturas reais, escaneou prefab existente com licença terceira não redistribuível e construiu AssetBundles com SHA-256. Painel Blazor em `/Manager/AssetArchitect/AssetArchitectManager`. Testes: `AssetArchitectTests` 15/15 + Mongo 1/1; `roh-world-restart.sh`: 105/105 antes/depois do reinício; backend Release 217/217 (9 Mongo ignorados sem porta descartável), launcher 2/2. Blender não instalado (provider/script opcionais não executados); Addressables package ausente, distribuição usa AssetBundles nativos. [Evidências](docs/roh-baseline.md#asset-architect-roh-019-em-24122026). |
| 2026-12-24 | ROH-014 | Matriz de validação completa do vertical slice | Núcleo backend/serviços/Unity-core validado em Debug e Release com reinício de PostgreSQL e MongoDB: backend 204/204 em Debug e 204/204 em Release nas duas fases, launcher Release 2/2, Unity PlayMode isolado 4/4 e compilação batchmode do pacote `ROH.WorldBuilder` (0 erros CS). Pendências para fechar alpha jogável: catálogo artístico aprovado, integração da cena `MainWorld.unity` (ignorada no Git), transporte de jogo dedicado para Building/Gameplay, build cliente final e playtest humano. [Evidências](docs/roh-baseline.md#consolidacao-do-vertical-slice-em-24122026). |
| 2026-12-24 | ROH-011 / ROH-014 | Repetição de ataques | Recibo vinculado a personagem, mundo e alvo, com loot original. Recibos antigos sem vínculo são recusados sem reaplicar o ataque. `dotnet test src/Test/ROH.Test --no-restore -c Debug --filter FullyQualifiedName~GameplayLoopTests` passou (3/3, caso Mongo sem banco retorna cedo). `bash scripts/roh-world-restart.sh --no-restore -c Release` passou 106/106 antes e depois do reinício do MongoDB, incluindo o replay real. Próximo passo é validar o transporte com duas sessões. Escritas em documentos separados ainda não são transacionais. |
| 2026-12-24 | ROH-014 | Transporte de construção e gameplay em andamento | O host isolado valida dois clientes WebSocket autenticados, posição aceita, casa com débito único, combate concorrente, equipamento e missão persistidos. Backend Debug e Release 239/239 em cada fase, launcher Release 2/2. Próximos passos incluem a visualização compartilhada da construção e a confirmação antes de habilitar o protocolo fora do teste. [Evidências](docs/roh-baseline.md#transporte-isolado-de-construção-e-gameplay-roh-014-em-24122026). |
| 2026-12-24 | ROH-007 / ROH-014 | Casa e muro compartilhados no host isolado | `Smoke.Sync` entrega a mesma construção persistente aos dois clientes .NET no chunk (0, -1), com IDs estáveis, atualização incremental e recuperação após reinício. Backend 240/240 antes e depois de reiniciar PostgreSQL e MongoDB em Debug e Release. Lote plano só aceita colocações sem rotação. Permanecem a confirmação do protocolo fora dos testes, integração visual Unity, recuperação de escritas parciais e playtest. [Evidências](docs/roh-baseline.md#réplica-compartilhada-do-lote-de-construção). |
| 2026-12-24 | ROH-014 | Ambiente descartável para transações | `bash scripts/roh-realtime-smoke.sh --restart --no-restore -c Debug` passou 240/240 antes e depois de reiniciar PostgreSQL e o replica set MongoDB de nó único. Os clientes de teste usam a porta local publicada pelo Podman. Log em `/tmp/roh-atomic-baseline.log`. O script `roh-world-restart.sh` mantém a cobertura de MongoDB standalone. Próxima etapa é testar a reversão do débito e da estrutura quando a gravação do recibo falha. |
| 2026-12-24 | ROH-007 / ROH-014 | Construção transacional no host de teste | O MongoDB rejeitou o recibo de teste sem deixar débito, revisão ou estrutura. Duas execuções concorrentes da mesma colocação geraram um único débito. Filtro Debug 5/5, Release 241/241, standalone 106 com 1 ignorado, em ambas as fases. Próxima etapa é proteger combate e recompensas. [Evidências](docs/roh-baseline.md#escritas-atômicas-no-host-isolado-em-24122026). |
| 2026-12-24 | ROH-011 / ROH-014 | Combate e recompensas transacionais | A rejeição do recibo reverteu dano, XP, loot e missão. Dois personagens concorrentes produziram um vencedor e duas entregas simultâneas geraram uma recompensa. Debug e Release 242/242 nas duas fases, launcher 2/2. Sem ativação no Gateway normal. Falta exercitar renascimento pelo socket após reinício. [Evidências](docs/roh-baseline.md#combate-e-recompensas). |
| 2026-12-24 | ROH-011 / ROH-014 | Renascimento sob demanda após reinício | O ataque considera o prazo persistido pelo servidor se a região perdeu o tick. Teste com dois clientes cobre o instante anterior ao prazo, replay, recompensa e disputa após renascimento. Filtro 5/5, Debug e Release 243/243 nas duas fases. Ainda faltam confirmação para ativação no Gateway de desenvolvimento, integração Unity e playtest. [Evidências](docs/roh-baseline.md#renascimento-após-reinício-em-24122026). |
| 2026-12-25 | ROH-006 | `ChunkSessionBehaviour` e convergência PlayMode de dois clientes | `ChunkSessionBehaviour` (MonoBehaviour reutilizável, sem editar cenas) liga `WebSocketService`, `ChunkRealtimeSocket<GameObject>`, `ChunkStreamer<GameObject>` e `UnityChunkPrefabs` com rastreamento de alvo, polling não destrutivo (`ChunkClientSession.HasPendingRequestFor`) e `OnDestroy()` limpo. PlayMode Unity 6000.6.7f1 passou 5/5 (incluindo convergência de dois clientes no chunk negativo `(0, -1)` com casa/muro em `(8, 0, -8)` e `(14, 0, -8)`, delta, reconexão e unload). `ChunkRealtimeClientTests` 6/6 e compilação Unity principal com 0 erros CS (`Assembly-CSharp.csproj` restaurado). [Evidências](docs/roh-baseline.md#sessao-de-chunks-no-unity-em-25122026). |
| 2026-12-25 | ROH-008 | Adaptador Unity para patches de terreno e rollback | `UnityTerrainPatchApplier` e `TerrainStateBlob` em `ROH.WorldBuilder/Runtime` decodificam blobs SHA-256 compatíveis bit a bit com `TerrainStateCodec` (`0x54484F52`, v1, teto 12 MiB), validam dimensões antes de mutar `TerrainData`, aplicam alturas, alphamaps normalizados, holes (`1 -> false`) e details, e restauram baseline exatamente no rollback. `scripts/roh-unity-terrain.sh` (Unity 6000.6.7f1 PlayMode): 2/2. [Evidências](docs/roh-baseline.md#adaptador-unity-para-patches-de-terreno-em-25122026). |
| 2026-12-25 | ROH-007 | Validador local de ghost preview para construção no Unity | `BuildingPreviewValidator` (puro C#, não confiável/apenas feedback visual) em `Assets/_ROH/World` espelha as checagens de limites do chunk, distância, inclinação, sobreposição local e recursos contra os `ChunkPiece` carregados, inclusive em chunks negativos. `BuildingPreviewValidatorTests` + `ChunkRealtimeClientTests` Release: 7/7. [Evidências](docs/roh-baseline.md#validador-local-de-ghost-preview-em-25122026). |
| 2026-12-25 | ROH-019 / Infra | Build Docker Compose corrigido | `.dockerignore` excluía todo `src/Unity/`, mas `ROH.Service.World` compila arquivos de `src/Unity/ROH.WorldBuilder/Runtime/Core`; o contexto agora mantém apenas esse núcleo procedural puro. `podman compose -f compose.yml build` concluiu com exit 0 e todas as imagens (`gateway`, `blazor`, APIs e worker) foram construídas. |
| 2026-12-25 | ROH-019 / Infra | Autorização admin e persistência Mongo do Asset Architect | JWT validado no servidor e allowlist `ROH_ASSET_ARCHITECT_ADMIN_IDS` fail-closed; reviewer derivado do `jti`; painel Blazor compartilha runtime com Mongo e `compose.yml` liga o serviço ao `mongodb` saudável. Testes JWT/política 7/7, backend Debug 241 aprovados (11 ignorados), build Release do Site 0 erros e `podman compose -f compose.yml build blazor` exit 0. Sem teste de browser/container em execução; falta exercitar o painel contra Mongo real. [Evidências](docs/roh-baseline.md#autorização-administrativa-e-persistência-do-asset-architect-em-25122026). |
| 2026-12-25 | ROH-019 / Infra | Lote limitado de pedidos pendentes no Asset Architect | `ProcessPendingRequestsAsync(1..20)` processa pedidos pendentes em sequência pela resolução/geração/validação existentes; cada pedido segue `AwaitingReview` com aprovação humana obrigatória, sem auto-publicação nem exposição no catálogo. Serviço admin exige autorização e a tela ganhou o botão `Process pending` (até 10 por clique). `AssetArchitectTests` 16/16 (+1 Mongo ignorado), backend Debug 242 aprovados (11 ignorados), `ROH.Site` Release 0 erros e `podman compose -f compose.yml build blazor` exit 0. Sem teste de browser/Mongo em execução. [Evidências](docs/roh-baseline.md#processamento-em-lote-de-pedidos-pendentes-do-asset-architect-em-25122026). |
| 2026-12-25 | ROH-019 / Infra | Cobertura admin, `ROH_KEY_TOKEN` no Compose e verificação em navegador | `AssetArchitectAdminServiceTests` cobre negação fail-closed por token/allowlist sem mutação, reviewer derivado do `jti`, lote limitado com revisão humana, inicialização concorrente/recuperação e persistência Mongo após reinício. `compose.yml` encaminha `ROH_KEY_TOKEN` a `gateway`, `blazor`, `api-versionfiles` e `api-login`. Backend Debug 245 aprovados (12 ignorados), `roh-world-restart.sh` 117 aprovados/2 ignorados nas duas execuções, `ROH.Site` Release 0 erros e `compose config` confirmado. Firefox headless via Marionette abriu o painel autenticado e confirmou `ACCESS DENIED` para JWT válido fora da allowlist; painel sem pedidos pendentes não exercitou revisão contra Mongo pelo browser. [Evidências](docs/roh-baseline.md#cobertura-admin-token-compartilhado-e-verificacao-em-navegador-em-25122026). |
| 2026-12-25 | ROH-019 / Infra | Idempotência e concorrência da fila do Asset Architect | `ProcessRequestAsync` não reprocessa pedidos em `AwaitingReview` (regeneração continua explícita) e `ProcessPendingRequestsAsync` serializa lotes concorrentes por processo, evitando selecionar o mesmo pedido ou pular pendentes. Testes novos em `AssetArchitectTests`; filtro Asset Architect/admin 21 aprovados/2 Mongo ignorados, backend Debug 247 aprovados/12 ignorados, `roh-world-restart.sh` 119 aprovados/2 ignorados antes e depois do restart, `ROH.Site` Release 0 erros. Serialização distribuída entre múltiplas instâncias permanece fora de escopo. [Evidências](docs/roh-baseline.md#idempotencia-da-fila-do-asset-architect-sob-reprocessamento-e-lotes-concorrentes-em-25122026). |

Ao iniciar uma tarefa, registre progresso nesta seção ou issue equivalente. Ao concluir, inclua commit/PR, resultados e pendências. Atualize roadmap quando necessário, com razão. Decisões de lore, alteração de protocolos/stack, custos, licenças, produção ou mudanças destrutivas exigem confirmação do proprietário.
