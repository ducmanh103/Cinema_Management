const calendar = document.querySelector('.day-strip');
const selectedDay = calendar.querySelector('[aria-current]');
if (selectedDay) calendar.scrollLeft = selectedDay.offsetLeft - (calendar.clientWidth - selectedDay.offsetWidth) / 2;
