# Fatia

Fatia divide textos em trechos para recuperação de informação no .NET 10. Use o divisor recursivo para texto simples, o divisor de frases para português e inglês, ou os divisores para Markdown e código-fonte.

~~~csharp
using Fatia;

var splitter = new SentenceChunker(SentenceLanguage.Portuguese);
foreach (var chunk in splitter.Split("Olá! Tudo certo?", new ChunkOptions(11)))
{
    Console.WriteLine(chunk.Text.TrimEnd());
}
~~~

~~~text
Olá!
Tudo certo?
~~~

O [guia de segmentação](docs/chunking.md) explica os limites, os metadados e as restrições conhecidas. Os projetos `Fatia.Vectors`, `Fatia.Extensions.AI` e a CLI têm a estrutura inicial para as próximas etapas.
