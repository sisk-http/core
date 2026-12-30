# Guia de estilo de código

Este guia consolida as preferências de Gabriel para escrever, organizar e revisar código. Nasceu no Sisk, mas as **50 regras** não pressupõem C#, HTTP, orientação a objetos nem um framework. As escolhas de linguagem e ferramentas ficam nos perfis ao final. Em outro repositório, copie as regras gerais e substitua os perfis locais.

**Legibilidade é requisito da primeira entrega.** Código direto mostra a decisão, o fluxo e os efeitos colaterais sem obrigar o leitor a reconstruí-los. O objetivo não é usar menos linhas ou mais abstrações: é tornar a próxima mudança menor e mais segura.

**Como aplicar.** Preserve o contrato existente, salvo quando a tarefa pedir para mudá-lo. Use o formatador e as convenções obrigatórias do projeto para a forma; use este guia para decidir como expressar a intenção. Regras formuladas como preferências admitem exceções quando a alternativa é mais clara, segura ou tem desempenho comprovadamente melhor. Justifique exceções não óbvias perto do código; não reformate arquivos alheios à mudança.

## Legibilidade e formatação · 1–10

1. **Escreva código direto, não condensado.** Não misture validação, transformação e efeito numa expressão só para economizar linhas. Uma variável intermediária vale a pena quando dá nome a uma decisão ou permite inspecionar um resultado.
2. **Agrupe instruções por etapa.** Mantenha juntas as linhas que cumprem a mesma função. Use uma linha em branco entre etapas distintas, como validar, montar e enviar; não entre cada instrução.
3. **Declare perto do primeiro uso.** Não reserve um bloco no topo para variáveis que só interessam a etapas posteriores. Mantenha o menor escopo útil, sem mudar a ordem de avaliação nem a duração de um recurso.
4. **Expanda estruturas aninhadas.** Objetos de configuração, mapas, listas e estruturas semelhantes devem expor sua hierarquia. Quando expandir, ponha uma entrada por linha, indente por nível e alinhe os fechamentos com o nível de abertura. Uma estrutura plana e curta pode ficar em uma linha.
5. **Quebre cadeias longas por operação.** Deixe visível o valor inicial e ponha uma chamada por linha. Se a cadeia esconder uma ramificação, uma mutação ou várias etapas semânticas, separe-a em instruções legíveis.
6. **Quebre chamadas densas por argumento.** Em listas longas, ponha um argumento por linha; se um argumento também for complexo, dê nome ao seu valor antes da chamada. Mantenha chamadas curtas e claras em uma linha.
7. **Quebre condições longas por cláusula lógica.** Indente continuações para mostrar o agrupamento. Use parênteses ou nomes quando a precedência não for evidente. Não antecipe uma avaliação que antes dependia de curto-circuito.
8. **Use corpo explícito em condições longas.** Mesmo com uma única instrução, escreva um bloco no estilo natural da linguagem: chaves quando existirem, indentação ou delimitadores equivalentes nos demais casos. A ação não deve se confundir com a condição.
9. **Prefira saídas antecipadas para pré-condições.** Trate entradas inválidas e casos especiais antes do fluxo principal quando isso reduzir aninhamento. Preserve qual erro tem prioridade e garanta a liberação de recursos em cada saída.
10. **Deixe a formatação mecânica para as ferramentas.** Reuse o formatador e o linter do projeto para indentação, importações e quebras obrigatórias. Evite alinhamentos manuais que obriguem a modificar linhas vizinhas ao renomear algo.

## Nomes, valores e expressões · 11–19

11. **Dê nomes descritivos e, por padrão, em inglês.** Use o vocabulário do domínio: `selectedBucket` é mais preciso que `currentData`. Evite abreviações obscuras; outro idioma é válido quando já faz parte do domínio ou da convenção local.
12. **Faça o nome anunciar a ação.** Use nomes que separem consulta de comando. Quem chama `saveReport` espera escrita; quem chama `formatReport` não. Se uma consulta também iniciar I/O ou alterar estado de modo relevante, deixe isso evidente no nome ou contrato.
13. **Expresse booleanos como perguntas positivas.** Prefira `isReady`, `hasPermission` ou `shouldRetry` a `flag`, `ok` ou nomes com negação dupla. Use um estado nomeado quando combinações de vários booleanos representarem estados de negócio.
14. **Não esconda significado em literais.** Em chamadas como `send(3000, true)`, esclareça unidade e intenção com parâmetros nomeados, opções ou constantes adequadas à linguagem. Não extraia uma constante se o literal for autoexplicativo, como o `0` usado para comparar uma contagem vazia.
15. **Distinga ausência de valor válido.** Campo ausente, nulo, vazio, `0` e `false` podem ter significados diferentes. Só os trate da mesma forma se o contrato disser isso. Não use um teste genérico de valor verdadeiro para decidir se um campo opcional deve ser transmitido.
16. **Prefira padrões nativos para decisões simples.** Use a expressão condicional, seleção por casos, casamento de padrões ou equivalente mais claro da linguagem. Escolha um bloco se a decisão tiver efeitos ou precisar mostrar por que chegou àquele resultado.
17. **Use funções anônimas para operações realmente simples.** Uma transformação local como normalizar uma string pode ficar junto da chamada que a usa. Se o corpo acumular regras, efeitos ou ramificações, dê nome à responsabilidade ou escreva as etapas explicitamente.
18. **Modele dados para evitar combinações inválidas.** Use tipos, variantes, estruturas ou validação de construção para expressar o que pode coexistir. Se uma operação só pode ter sucesso com dados ou falhar com um erro, evite um objeto em que ambos possam estar presentes sem significado definido.
19. **Explicite estados limite que mudam a experiência.** Coleção vazia, um item e vários itens pedem caminhos próprios quando o resultado muda. Expresse essa diferença na origem da decisão em vez de espalhar testes de contagem por vários consumidores.

## Funções, arquivos e responsabilidades · 20–29

20. **Prefira o estilo funcional onde couber.** Transformações que dependem só das entradas e não alteram estado externo são mais fáceis de testar e combinar. Prefira imutabilidade nos dados compartilhados; use mutação local ou um laço explícito quando isso deixar o algoritmo mais claro.
21. **Deixe efeitos colaterais visíveis.** Mantenha leitura de rede, escrita em disco, alteração de estado compartilhado e emissão de eventos em etapas identificáveis. Não esconda um efeito dentro de uma função que parece apenas converter um valor.
22. **Extraia por responsabilidade, não por contagem de linhas.** Mantenha a lógica no ponto de uso quando um helper de uso único só adicionar um salto. Preserve ou extraia um helper se ele nomear uma responsabilidade, proteger um contrato ou evitar que uma regra seja reimplementada.
23. **Reaproveite o que o projeto já oferece.** Leia implementações vizinhas e procure helpers, extensões, políticas e testes semelhantes. Se a regra existente serve, reutilize-a; não crie uma versão local apenas para evitar entender a original.
24. **Dê uma origem única a cada regra.** Resumo, detalhe e mensagem acessível não devem decidir singular/plural separadamente. Compartilhe a regra quando ela for a mesma; código parecido que atende a contratos diferentes não precisa de uma abstração em comum.
25. **Agrupe arquivos pelo que muda junto.** Organize por módulo, funcionalidade ou responsabilidade conforme o projeto. Um arquivo `utils` não é destino automático: coloque cada função perto da responsabilidade que ela atende, até existir motivo para torná-la compartilhada.
26. **Mantenha a granularidade útil para navegação.** Divida um arquivo quando puder nomear partes com responsabilidades distintas. Mantenha código coeso junto quando separar só obrigar o leitor a abrir mais arquivos para entender uma mudança.
27. **Faça o fluxo principal mostrar a sequência.** Quem abre o ponto de entrada deve conseguir seguir validação, decisão, efeito e resultado, na ordem em que ocorrem. Detalhes podem estar em outras funções, mas o leitor não deve percorrer vários níveis para descobrir o que acontece primeiro.
28. **Mantenha uma fonte de verdade para cada estado.** Derive texto e indicadores do mesmo estado de seleção. Se mouse, foco e teclado fazem a mesma seleção, chame a mesma operação em vez de sincronizar três estados independentes.
29. **Mantenha a mudança no escopo necessário.** Remova o que a alteração tornou obsoleto, mas não aproveite para renomear ou reformatar a vizinhança. Não altere comportamento, estilo global e organização em lote no mesmo diff se puder revisar cada mudança separadamente.

## Arquitetura e contratos · 30–38

30. **Adote a menor arquitetura que resolva o problema.** Não crie camadas, fábricas ou contêineres só porque outro projeto usa. Compare alternativas pelos custos concretos de alteração, teste e operação; se a solução pedida tiver um custo desnecessário, explique e proponha outra.
31. **Separe regras do meio que as executa.** Quando fizer diferença, concentre decisões de negócio no módulo que as possui e deixe transporte, persistência e apresentação adaptarem entradas e saídas. Um script simples não precisa reproduzir a arquitetura de um serviço.
32. **Abstraia no ponto real de variação.** Introduza um contrato quando houver implementações substituíveis, uma fronteira externa ou um acoplamento que precisa ser isolado. Não crie um wrapper sobre toda dependência nem uma interface para cada tipo por hábito.
33. **Torne as dependências visíveis.** Passe serviços, configuração e recursos pelo ponto em que o código é composto, no estilo do projeto. Evite buscas em registradores globais e dependências circulares: devem ser claras as coisas necessárias para usar e testar um módulo.
34. **Mantenha pequena a superfície pública.** Exponha só o que consumidores precisam e trate tudo que expuser como compromisso de manutenção. Preserve a possibilidade de reorganizar detalhes de implementação sem obrigar consumidores a mudar.
35. **Preserve o comportamento observável ao refatorar.** Confira valores padrão, campos opcionais, formato, ordenação, precedência das validações, erros e efeitos. Se algum desses pontos mudar de propósito, declare a mudança e teste o contrato novo em vez de vendê-la como limpeza.
36. **Dê dono e duração a estado e recursos.** Deixe claro quem cria, usa e fecha a conexão, o arquivo ou o stream, inclusive sob cancelamento e erro. Explicite se uma operação recebe algo emprestado, assume sua posse ou só pode consumi-lo uma vez.
37. **Valide nas fronteiras e proteja os invariantes internos.** Trate dados de rede, arquivos, entrada do usuário e configuração como não confiáveis. Valide formato e limites; aplique autorização onde o acesso é decidido. Depois da validação, trabalhe com a representação validada em vez de espalhar a conversão pelos consumidores.
38. **Mantenha segredos fora do código e das saídas.** Use o mecanismo de configuração segura do projeto. Não grave credenciais em exemplos, fixtures, logs ou mensagens públicas. Evite editar arquivos sensíveis, como `.env`; quando for indispensável, faça uma cópia protegida e documente a alteração sem expor valores.

## Erros, desempenho e manutenção · 39–45

39. **Trate falhas onde houver o que fazer.** Capture uma falha para recuperar, traduzi-la ou acrescentar contexto útil. Preserve sua causa quando o mecanismo permitir. Na resposta pública, dê informação acionável sem expor detalhes internos. Não ignore erros nem prometa sucesso quando o efeito solicitado não aconteceu.
40. **Não faça fallback por reflexo.** Prefira uma falha clara a um resultado aparentemente válido que mascara o problema. Se não houver alternativa viável, delimite quando o fallback dispara, o que deixa de garantir e como saber que foi acionado.
41. **Torne explícitas as políticas de espera e repetição.** Propague cancelamento quando houver suporte e estabeleça limites para espera, volume ou repetição conforme o recurso. Só repita operações que podem ser repetidas com segurança ou que protegem contra efeitos duplicados.
42. **Comente o motivo, junto da decisão.** Coloque o comentário imediatamente acima da instrução ou bloco que ele explica. Registre restrições, invariantes ou ordem obrigatória; não traduza a sintaxe. Quando o comentário registrar uma decisão, anote a data e, se útil, uma data de revisão.
43. **Deixe uma saída para cada workaround.** Documente por que existe, onde não funciona e o que precisa mudar para ser removido. Um link para issue, a versão que introduz a correção ou a condição de remoção vale mais que um `TODO` sem contexto.
44. **Evite trabalho repetido antes de micro-otimizar.** Baseie algoritmo e estrutura de dados no acesso que ocorre de fato. Elimine consultas redundantes, passagens e cópias desnecessárias quando não trouxerem benefício de clareza nem fizerem parte do contrato.
45. **Meça antes de sacrificar legibilidade por desempenho.** Reproduza a carga relevante, obtenha uma linha de base e compare a métrica que importa: latência, vazão, alocações ou custo, por exemplo. Se a otimização for pouco intuitiva, deixe a justificativa e o cenário que a motivaram.

## Testes e revisão · 46–50

46. **Teste o contrato, não a decomposição interna.** Verifique saídas, efeitos e falhas que um consumidor consegue observar. Evite fazer um teste depender de qual helper privado foi chamado se o caminho interno puder mudar sem alterar o contrato.
47. **Cubra caminhos que podem falhar de maneiras diferentes.** Teste o fluxo comum, limites e erros relevantes. Uma correção deve, quando viável, ter um teste que falhe sem ela; não acrescente casos que só repetem o código ou o comportamento trivial da linguagem.
48. **Mantenha os testes claros e reproduzíveis.** Dê a cada teste um nome que indique o cenário e a expectativa. Use o harness existente, controle relógio, aleatoriedade e integrações quando afetarem o resultado e evite pausas arbitrárias para sincronizar. Sem harness, proponha o menor que cubra o risco, em vez de trazer uma infraestrutura de testes por hábito.
49. **Documente o contrato no mesmo trabalho que o muda.** Atualize os exemplos, instruções e notas de compatibilidade afetados. Para APIs públicas, registre padrões, restrições e condições de erro; exemplos devem usar a API real, não um desenho que só existe na documentação.
50. **Revise pensando na próxima mudança, não na contagem de linhas.** Pergunte: “Se eu mudar só o caso vazio ou a ação do teclado, onde mexo e o que mais posso afetar?”. Compare com a implementação anterior e os arquivos vizinhos. Na descrição da mudança, informe o que foi verificado; prefira inglês para commits e descrições de PR, salvo convenção local.

## Exemplo: campos opcionais e etapas visíveis

Neste contrato, `prompt` deve conter texto além de espaços em branco, e `options` é um objeto cujos campos `seed` e `preview` são opcionais. `undefined` omite a chave, mas `0`, `false` e `null` explícito são enviados sem conversão. A chamada externa ocorre somente após a validação.

**Evite quando a construção começar a esconder decisões:**

```js
function generateImage(prompt, options, client) {
    if (typeof prompt !== 'string' || prompt.trim() === '') throw new TypeError('A prompt is required.');
    const payload = { prompt, ...(options.seed !== undefined ? { seed: options.seed } : {}), ...(options.preview !== undefined ? { preview: options.preview } : {}) };
    return client.generate(payload);
}
```

**Prefira mostrar a validação, a construção e o envio:**

```js
function generateImage(prompt, options, client) {
    if (typeof prompt !== 'string' || prompt.trim() === '') {
        throw new TypeError('A prompt is required.');
    }

    const payload = { prompt };

    if (options.seed !== undefined) {
        payload.seed = options.seed;
    }

    if (options.preview !== undefined) {
        payload.preview = options.preview;
    }

    return client.generate(payload);
}
```

O segundo trecho não troca `!== undefined` por um teste de valor verdadeiro, não altera o texto enviado com `trim()` e não cria um helper só para atribuir dois campos. Aplique a mesma ideia em outras linguagens usando a representação de ausência do contrato.

## Perfis locais

### C# e Sisk

- **Formatação no core:** siga o [`.editorconfig` de `src/`](src/.editorconfig). Ele configura quatro espaços, chave de abertura na mesma linha, imports `System` primeiro e espaços em chamadas como `Map ( route )`. A configuração aplicável e os arquivos vizinhos orientam o código novo; não migre estilos antigos ao fazer outra mudança.
- **Transformações e lambdas:** prefira expressões funcionais e lambdas curtas, como `names.Select ( name => name.ToUpperInvariant () )`. Use `.Pipe(...)` quando o helper já existir no projeto e deixar a transformação mais fácil de seguir. Não introduza uma extensão só para converter instruções claras em uma cadeia.
- **Decisões por valor:** prefira uma expressão `switch` com padrões para escolher um valor a partir de casos claros, em vez de ternários encadeados ou de atribuir a mesma variável em vários blocos. Quando há efeitos ou validações com saídas próprias, mantenha os blocos explícitos.
- **Padrões e ausência:** use `if (candidate is { } value)` para capturar uma estrutura anulável que tem valor. Use `if (options is { Enabled: true, MaximumAttempts: > 0 })` para agrupar verificações sobre o objeto quando `null` deve resultar em falso. Use `string.IsNullOrWhiteSpace ( value )` quando a regra rejeitar `null`, vazio e texto só com espaços. Ao refatorar, confirme que a semântica continua a mesma.
- **Dados e intervalos:** prefira `record` para DTOs e valores imutáveis quando a igualdade por valor fizer sentido; um `record` não torna imutável uma coleção mutável que recebe. Prefira `text[0..10]` a `text.Substring ( 0, 10 )` para um intervalo equivalente, com os mesmos requisitos sobre o tamanho do texto.
- **Chamadas e strings:** nomeie argumentos de significado opaco, como `await SendAsync ( maxAttempts: 3, allowRetry: true )`. Prefira `StringBuilder` para construir texto por concatenação repetida em laços; não o use por padrão para juntar poucas strings previsíveis.
- **Abstração na prática:** [`HttpServerEngine`](src/Http/Engine/HttpServerEngine.cs) é uma fronteira com variação real: o [`HttpListenerAbstractEngine`](src/Http/Engine/HttpListenerAbstractEngine.cs) e o [`CadenteHttpServerEngine`](cadente/Sisk.Cadente.CoreEngine/CadenteHttpServerEngine.cs) implementam esse contrato. A lição portátil é abstrair onde já existe uma diferença de implementação relevante, não reproduzir a hierarquia em qualquer projeto.
- **Ciclo de vida na prática:** [`HttpRequest.GetRequestStream()`](src/Http/HttpRequest.cs) tem um contrato de leitura: [`HttpRequestTests`](tests/Sisk.Core/Tests/HttpRequestTests.cs) verifica que uma chamada após `GetBodyContents()` lança exceção. O teste observa o efeito da ordem das chamadas, sem exigir como a implementação controla a leitura.

### JavaScript, estilos e prévia local

- **Bun:** prefira para executar JavaScript e escrever scripts rápidos quando o projeto permite. Mantenha o runtime e o gerenciador já adotados quando a tarefa não for uma migração.
- **Cascadium/XCSS:** prefira nos projetos que o adotam, inclusive para expressar a hierarquia com seletores aninhados. Não introduza o compilador ou converta CSS existente incidentalmente; a regra portátil é que a hierarquia do estilo seja fácil de localizar e entender.
- **Prévia estática:** se não houver um comando no projeto, prefira `php -S localhost:8000` a partir da pasta pública a ser servida. É uma ferramenta de prévia local, não requisito de arquitetura ou produção.
