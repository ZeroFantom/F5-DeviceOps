const products=[['steam','Steam'],['epic','Epic Games Launcher'],['battlenet','Battle.net'],['riot','Riot Client'],['tlauncher','TLauncher'],['ea-app','EA app'],['ubisoft','Ubisoft Connect'],['gog','GOG GALAXY']] as const;
const launchers=(verb:string,label:string)=>products.map(([key,name])=>[label+' · '+name,'app-'+verb+'-'+key] as const);
export const appCommands=[
 ['Открыть YouTube','app-youtube'],['Запустить Discord','app-discord'],['Остановить профиль F5','app-stop-media'],
 ...launchers('open','Открыть'),...launchers('refresh','Обновить у издателя'),...launchers('site','Сайт издателя')
] as const;
export const appGroups:Record<string,string>={'app-open-steam':'Открыть лаунчер','app-refresh-steam':'Обновить лаунчер','app-site-steam':'Сайт лаунчера'};
export const appGroup=(key:string)=>key.replace(/^(app-(open|refresh|site)-).+$/,'$1steam');
export const mediaCommand=(key:string)=>['app-youtube','app-discord','app-stop-media'].includes(key);
export function appReady(pc:{desktopAppsReady?:boolean;launcherOpenReady?:boolean;appsStatus?:string|null;serviceVersion?:string|null},kind:string){
 if(kind==='app-stop-media')return pc.appsStatus!=='paused'&&(!!pc.desktopAppsReady||!!pc.serviceVersion&&pc.serviceVersion===document.documentElement.dataset.release);
 if(!appCommands.some(([,id])=>id===kind))return false;
 return !!pc.desktopAppsReady||!!pc.launcherOpenReady&&(mediaCommand(kind)||/^app-(open|site)-/.test(kind));
}
export function appHelp(kind:string){
 if(kind==='app-stop-media')return 'Завершить только профиль Zapret, запущенный F5 на этом ПК.';
 if(kind==='app-youtube'||kind==='app-discord')return 'Zapret · проверка сохранённого ALT и подбор по доступности сайта. '+(kind==='app-youtube'?'Проверка через Selenium при наличии ChromeDriver, затем открытие в браузере ПК.':'Запуск подписанного Discord или переход к загрузке, если клиент отсутствует.');
 if(kind.startsWith('app-open-'))return 'Один ПК · запуск установленного клиента после проверки расположения и издателя.';
 if(kind.startsWith('app-site-'))return 'Открыть страницу издателя в браузере выбранного ПК.';
 if(kind==='app-refresh-tlauncher')return 'Откроется сайт TLauncher. Установку и версию нужно проверить на ПК.';
 if(kind==='app-refresh-riot')return 'Откроется Riot Client. После штатного обновления служба сверит версию.';
 if(kind.startsWith('app-refresh-'))return 'Закройте клиент на C: или D:. F5 загрузит установщик издателя и сверит версию. В установщике сохраните текущую папку клиента. Windows может запросить подтверждение.';
 return '';
}

const reasons:Record<string,string>={
 locked:'Разблокируйте рабочий стол на ПК.',
 game:'На ПК запущена игра.',
 busy:'Завершите активное действие на ПК.',
 paused:'Идёт обновление компонентов F5.',
 stale:'Служба ждёт сигнал установленного агента в локальном сеансе Windows.',
 unavailable:'Проверьте Проводник Windows и запустите Agent без повышения прав.',
 shell:'Приложения и сайты доступны через Проводник. Обновление лаунчеров пока недоступно.'
};
export function launcherStatus(pc:{appsStatus?:string|null;automationStatus?:string|null;online:boolean;serviceOnline:boolean;desktopAppsReady?:boolean;launcherOpenReady?:boolean}){
 if(!pc.serviceOnline)return 'Нет связи со службой F5.';
 if(!pc.online)return 'Агент не в сети.';
 if(pc.desktopAppsReady)return 'Открытие приложений доступно.';
 if(pc.appsStatus&&reasons[pc.appsStatus])return reasons[pc.appsStatus];
 if(pc.launcherOpenReady)return reasons.shell;
 if(pc.automationStatus==='occupied')return reasons.busy;
 return 'Запуск не подтверждён. Обновите Agent и Service до 1.1.27 или новее для диагностики сеанса.';
}
