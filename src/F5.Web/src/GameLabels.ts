const labels:Record<string,string>={
 de_mirage:'Мираж',de_dust2:'Даст 2',de_inferno:'Инферно',de_nuke:'Нюк',de_ancient:'Эншент',de_anubis:'Анубис',de_overpass:'Оверпасс',de_vertigo:'Вертиго',de_train:'Трейн',de_cache:'Кэш',de_cbble:'Кобблстоун',cs_office:'Офис',cs_italy:'Италия',
 competitive:'Соревновательный',casual:'Обычный',deathmatch:'Бой насмерть',wingman:'Напарники',premier:'Премьер',scrimcomp2v2:'Напарники',gungameprogressive:'Гонка вооружений',
 survival:'Выживание',creative:'Творческий',adventure:'Приключение',normal:'Обычный',flat:'Плоский',large_biomes:'Большие биомы',amplified:'Расширенный',peaceful:'Мирная',easy:'Лёгкая',hard:'Сложная',
 all_pick:'Свободный выбор',captains_mode:'Режим капитанов',turbo:'Турбо',random_draft:'Случайный выбор',passive:'Пассивная',medium:'Средняя',unfair:'Нечестная'
};
export const gameLabel=(code?:string|null)=>code?labels[code.toLowerCase()]??code:'—';
