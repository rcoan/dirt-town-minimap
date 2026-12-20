# Dirt Town Minimap

Um minimapa para o jogo [Dirt Town](https://store.steampowered.com/app/5275590/) (Steam), no estilo do mapa do próprio jogo: fica no canto superior esquerdo da tela, segue você em tempo real e abre um mapa grande com os objetivos quando você aperta `M`.

![Mapa grande com a lista de objetivos](docs/mapa-grande.png)

| Minimapa | Zoom em um objetivo |
|---|---|
| ![Minimapa](docs/minimapa.png) | ![Zoom](docs/zoom.png) |

*Imagens geradas com o site Tamarack Ridges, de MrNiceGuy, da Steam Workshop.*

## O que ele faz

- **Minimapa no canto superior esquerdo**, centrado em você, com seta indicando a direção.
- **Mapa grande na tecla `M`**: arraste para mover, use a roda do mouse para dar zoom.
- **Visual parecido com o do jogo**: grama, mata, água, encostas, curvas de nível, estradas e trilhas.
- **Objetivos**: cada trabalho aparece como um retângulo vermelho com o nome. No mapa grande há uma lista com todos os contratos, as tarefas e o pagamento. Clicar em um contrato centraliza o mapa nele e mostra a descrição.
- **Marcador**: clique com o botão direito no mapa grande para marcar um ponto. Ele aparece no minimapa com a distância até lá.
- **Rastro**: uma linha laranja mostra por onde você passou nos últimos 15 segundos.
- **Máquinas e placas** do site aparecem no mapa.

## Antes de instalar: o que ele não faz

Leia isto primeiro, para não se frustrar.

- **A sua posição só aparece quando você está sentado em uma máquina de mod da Steam Workshop.** A pé, na moto e nas máquinas originais do jogo, a seta fica parada no último lugar conhecido. É uma limitação do sistema de mods do jogo (veja "Como funciona").
- **Só os sites da Workshop têm imagem.** Nos sites originais (Valley e Flower Hill) aparece apenas uma grade com o seu rastro.
- **O terreno mostrado é o original do site.** A terra que você moveu não aparece.
- **As máquinas aparecem onde nasceram**, não onde estão agora.
- **Um objetivo só fica verde** se foi concluído na sessão de jogo atual.
- **Não está na Steam Workshop** e não dá para publicar lá, porque é um programa separado do jogo.
- **Só Windows**, e o jogo precisa estar em tela cheia sem bordas ou em janela.

## O que você precisa

- Windows 10 ou 11
- Dirt Town na Steam
- [Python 3](https://www.python.org/downloads/) (só para instalar o rastreador)
- Pelo menos um mod de veículo assinado na Steam Workshop

## Como instalar

### 1. Baixe este repositório

Clique em **Code > Download ZIP** e extraia em uma pasta qualquer, ou use `git clone`.

### 2. Gere o programa

Dê dois cliques em `build.cmd`. Ele cria o `DirtTownMinimap.exe` usando o compilador que já vem com o Windows. Não precisa instalar nada.

### 3. Instale o rastreador nos seus mods

Com o jogo fechado, abra um terminal na pasta e rode:

```powershell
python install_tracker.py
```

Isso copia os seus mods de veículo da Workshop para a pasta `mods` do jogo e acrescenta algumas linhas em cada um, para a máquina informar a posição. Os mods originais da Workshop não são alterados.

### 4. Abra o minimapa e o jogo

Dê dois cliques em `DirtTownMinimap.exe` (ele fica na bandeja do Windows, perto do relógio) e abra o Dirt Town. Carregue um site da Workshop e sente em uma máquina de mod: a seta vermelha aparece em cerca de um segundo.

## Como usar

O minimapa só aparece enquanto o Dirt Town é a janela ativa.

| Tecla ou ação | O que faz |
|---|---|
| `M` | Abre e fecha o mapa grande |
| `Esc` | Fecha o mapa grande |
| Arrastar com o mouse | Move o mapa |
| Roda do mouse, `+` e `-` | Zoom |
| `F`, `Espaço` ou duplo clique | Volta a seguir você |
| Botão direito | Coloca ou remove o marcador |
| Clique em um objetivo da lista | Centraliza o mapa nele e mostra a descrição |
| `[` e `]` | Zoom do minimapa |
| `Delete` | Remove o marcador e a seleção |
| `H` e `V` | Espelha o mapa, se ele aparecer invertido em algum site |

Para sair, clique com o botão direito no ícone da bandeja e escolha **Sair**.

## Depois que um mod atualizar

As cópias com o rastreador não se atualizam sozinhas. Quando um mod receber atualização na Workshop, rode de novo:

```powershell
python install_tracker.py
```

Para rastrear só alguns mods, passe os ids deles (o `id` que está no `mod.toml`):

```powershell
python install_tracker.py jk_k8 jk_k11_giant
```

## Como desinstalar

```powershell
python install_tracker.py --remove
```

Isso apaga as cópias com o rastreador, e o jogo volta a usar os mods da Workshop. Depois é só fechar o minimapa pela bandeja e apagar a pasta.

## Ajustes

Ao fechar, o programa cria um arquivo `minimap.ini` ao lado do `.exe`. Você pode editar:

| Chave | O que é | Padrão |
|---|---|---|
| `mini_size` | Tamanho do minimapa, em pixels | 320 |
| `margin_x`, `margin_y` | Distância do canto da tela | 16 |
| `mini_zoom` | Zoom do minimapa, em pixels por metro | 2 |

## Problemas comuns

- **"sem posição" no minimapa:** você está a pé ou em uma máquina original do jogo, ou o jogo ainda não recarregou os mods. Reinicie o jogo depois de rodar o `install_tracker.py`.
- **O minimapa não aparece:** confira se o ícone está na bandeja e se o jogo está em tela cheia sem bordas ou em janela.
- **O mapa aparece em branco, só com grade:** o site é um dos originais do jogo, ou não tem imagem de altura que o programa consiga ler.
- **Apertar `M` em uma caixa de texto do jogo abre o mapa:** é esperado nesta versão; aperte `M` de novo para fechar.
- **Um mod parou de carregar:** olhe o arquivo `%APPDATA%\Dirt Town\dirttown.log` e procure por `mod: refused`. Se o problema for a cópia, rode `python install_tracker.py --remove`.

## Como funciona

O sistema oficial de mods do Dirt Town só permite criar veículos. Os scripts desses veículos não conseguem desenhar nada na tela, mas conseguem ler a própria posição e escrever uma linha no log do jogo. O projeto junta essas duas coisas:

1. **O rastreador** (`install_tracker.py`) acrescenta um trecho ao script de cada máquina de mod. Enquanto alguém está sentado nela, a máquina escreve a posição no log cerca de 7 vezes por segundo.
2. **O overlay** (`DirtTownMinimap.exe`) é um programa separado que fica por cima do jogo. Ele acompanha o log, descobre qual site foi carregado e lê as posições.
3. **O mapa** é desenhado a partir dos arquivos do próprio site: a imagem de altura, as árvores, a água, as estradas, os trabalhos, as máquinas e as placas.

O programa não altera o jogo nem lê a memória dele. Ele só lê o log e os arquivos dos sites.

## Para quem quer mexer no código

| Arquivo | O que é |
|---|---|
| `Minimap.cs` | O overlay inteiro, em C# 5 com WinForms, sem dependências |
| `install_tracker.py` | Instala e remove o rastreador nos mods |
| `build.cmd` | Compila o overlay |
| `test/*.log` | Logs de exemplo com posição simulada |

Para gerar imagens de teste sem abrir o jogo (precisa ter o site correspondente baixado):

```powershell
.\DirtTownMinimap.exe --log test\tamarack.log --shot test\saida --pick 0
```

## Avisos

- Projeto de fã, sem ligação com os desenvolvedores do Dirt Town.
- Os mods de veículo continuam sendo dos seus autores. O rastreador só cria cópias no seu computador; não redistribua essas cópias.
- O jogo usa os mods do anfitrião em partidas online, então o rastreador pode não funcionar no multiplayer.
- Atualizações do jogo podem mudar o formato dos sites ou do log e quebrar o minimapa.
