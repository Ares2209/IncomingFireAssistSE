# IncomingFireAssist

Plugin Space Engineers 1 (via Pulsar) qui prédit la trajectoire des tirs et missiles qui arrivent,
la dessine en rouge et affiche une alerte sur le HUD si tu vas être touché, avec la direction d'esquive.

## Installation

1. Lance Space Engineers avec **Pulsar Legacy**.
2. Menu **Plugins** → **Sources** → **Add Development Folder** → choisis ce dossier.
3. À la question « Select a plugin data file? », réponds **Non**.
4. Active **IncomingFireAssist** dans la liste des plugins, puis redémarre le jeu.

Pulsar compile lui-même les `.cs` du dossier. Le `.csproj` sert seulement à l'éditeur et à `dotnet build`.

## En jeu

- **Ctrl + Maj + T** : active ou désactive l'assistance.
- **Assis dans un siège** (cockpit, siège passager, poste de contrôle) : toutes les armes sont affichées **sauf les gatlings et les tourelles intérieures**.
- **Pas assis** (à pied, ou aux commandes d'une télécommande ou d'une tourelle sans être dans un siège) : **seules les gatlings et les tourelles intérieures** sont affichées.
- Les tirs de **railgun** sont en **violet** et passent toujours en premier (dessin et HUD), même dans un tir de barrage.
- Les autres trajectoires sont dessinées jusqu'à la fin de la portée du tir :
  - **rouge vif** : va toucher un bloc du vaisseau (ou toi, à pied) ;
  - **orange** : frôle (entre dans la boîte englobante ou le rayon d'explosion sans toucher de bloc) ;
  - **rouge pâle** : tir lourd qui ne passera pas par toi ;
  - le trait très pâle derrière montre d'où vient le tir.
- La **cellule de la grille** qui va être touchée (un cube de 2,5 m sur grand vaisseau, 0,5 m sur petit) est encadrée
  en **jaune**, visible à travers les blocs. C'est la cellule elle-même qui est encadrée, pas tout le bloc qui l'occupe.
- Le HUD affiche le temps avant impact, la direction d'où vient le tir, la direction d'esquive
  (par rapport au cockpit), la distance à parcourir et l'accélération nécessaire, comparée à celle que tes propulseurs peuvent fournir.

## Comment ça prédit

- **Balles et obus** (gatling, autocanon, canon d'assaut, artillerie, railgun) : trajectoire exacte du jeu,
  `p(t) = P + V·t + ½·g·t²`. C'est une ligne droite dans l'espace, une parabole en gravité. Elle s'arrête à la portée max réelle du tir.
- **Missiles** : accélération dans l'axe jusqu'à la vitesse max, plus la gravité si l'arme l'active.
- **Ton vaisseau** : on prolonge sa vitesse et son accélération actuelles (« dans la continuité »).
  Les sous-grilles (rotors, pistons…) sont protégées aussi.
- **Missiles guidés** : en solo, la cible verrouillée est connue. En multijoueur, le client ne la connaît pas.
  Un missile guidé qui s'approche dans un cône de 30° est donc signalé « GUIDÉ sur toi ».

## Limites

- Un tir qui heurterait d'abord un autre objet (astéroïde, autre vaisseau) est quand même signalé.
- La rotation du vaisseau n'est pas prise en compte, seulement son déplacement.
- L'accélération disponible est une estimation : elle ignore la gravité et l'équilibrage des propulseurs.
- Armes de mods (WeaponCore…) : non gérées, elles n'utilisent pas les projectiles du jeu de base.

## Réglages

Dans `Settings.cs` : portée de détection, horizon de prédiction, marge, seuil « tir lourd »,
nombre de lignes HUD, cône des missiles guidés, son d'alerte.
