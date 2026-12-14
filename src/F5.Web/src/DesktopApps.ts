const products=[['steam','Steam'],['epic','Epic Games Launcher'],['battlenet','Battle.net'],['riot','Riot Client'],['tlauncher','TLauncher'],['ea-app','EA app'],['ubisoft','Ubisoft Connect'],['gog','GOG GALAXY']] as const;
const launchers=(verb:string,label:string)=>products.map(([key,name])=>[label+' · '+name,'app-'+verb+'-'+key] as const);
export const appCommands=[
 ['Открыть YouTube','app-youtube'],['Запустить Discord','app-discord'],['Остановить профиль F5','app-stop-media'],
 ...launchers('open','Открыть'),...launchers('refresh','Обновить у издателя'),...launchers('site','Сайт издателя')
] as const;
export const appGroups:Record<string,string>={'app-open-steam':'Открыть лаунчер','app-refresh-steam':'Обновить у издателя','app-site-steam':'Сайт лаунчера'};
export const appGroup=(key:string)=>key.replace(/^(app-(open|refresh|site)-).+$/,'$1steam');
export const mediaCommand=(key:string)=>['app-youtube','app-discord','app-stop-media'].includes(key);
export function appHelp(kind:string){
 if(kind==='app-stop-media')return 'Завершить только профиль Zapret, запущенный F5 на этом ПК.';
 if(kind==='app-youtube'||kind==='app-discord')return 'Zapret · проверка сохранённого ALT и подбор по доступности сайта. '+(kind==='app-youtube'?'Проверка через Selenium при наличии ChromeDriver, затем открытие в браузере ПК.':'Запуск подписанного Discord или переход к загрузке, если клиент отсутствует.');
 if(kind.startsWith('app-open-'))return 'Один ПК · запуск установленного клиента после проверки расположения и издателя.';
 if(kind.startsWith('app-site-'))return 'Открыть страницу издателя в браузере выбранного ПК.';
 if(kind.startsWith('app-refresh-'))return kind==='app-refresh-riot'||kind==='app-refresh-tlauncher'?'Обновление в официальном клиенте или на сайте. Завершите действия на ПК и запросите новую проверку ПО.':'Закройте клиент на C:. Запустится установщик с сайта издателя. Замену прежней версии выполняет установщик. Вход и подтверждение Windows доступны на ПК.';
 return '';
}
